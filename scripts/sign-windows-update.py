#!/usr/bin/env python3
"""Sign and verify Remote Buddy for Windows release packages with ECDSA P-256."""

from __future__ import annotations

import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import zipfile

SIGNATURE_VERSION = 1
SIGNATURE_ALGORITHM = "ecdsa-p256-sha256"
REQUIRED_SIGNED_FILES = ("RemoteBuddy.App.exe", "RemoteBuddyHidTap.dll")
SHA256_HEX_RE = re.compile(r"^[0-9a-fA-F]{64}$")
KEY_ID_RE = re.compile(r"^[a-zA-Z0-9._-]{1,32}$")


def find_openssl() -> str:
    found = shutil.which("openssl")
    if found:
        return found
    for candidate in (
        r"C:\Program Files\Git\usr\bin\openssl.exe",
        r"C:\Program Files\Git\mingw64\bin\openssl.exe",
    ):
        if Path(candidate).is_file():
            return candidate
    raise FileNotFoundError("Could not find openssl executable on PATH")


def sha256_file(path: Path) -> str:
    hasher = hashlib.sha256()
    with path.open("rb") as handle:
        while True:
            chunk = handle.read(65536)
            if not chunk:
                break
            hasher.update(chunk)
    return hasher.hexdigest().lower()


def hash_zip_required_files(zip_path: Path) -> dict[str, str]:
    files: dict[str, str] = {}
    with zipfile.ZipFile(zip_path, "r") as archive:
        entries = {
            info.filename.replace("\\", "/"): info
            for info in archive.infolist()
            if not info.is_dir()
        }
        for rel_path in REQUIRED_SIGNED_FILES:
            info = entries.get(rel_path)
            if info is None:
                raise ValueError(f"Required binary {rel_path} is missing from {zip_path.name}")
            hasher = hashlib.sha256()
            with archive.open(info, "r") as handle:
                while True:
                    chunk = handle.read(65536)
                    if not chunk:
                        break
                    hasher.update(chunk)
            files[rel_path] = hasher.hexdigest().lower()
    return files


def build_canonical_payload(
    key_id: str,
    tag: str,
    package_name: str,
    package_size: int,
    package_sha256: str,
    files: dict[str, str],
) -> bytes:
    lines = [
        "remote-buddy-windows-update-v1",
        f"key-id:{key_id}",
        f"tag:{tag}",
        f"package:{package_name}",
        f"package-size:{int(package_size)}",
        f"package-sha256:{package_sha256.lower()}",
    ]
    for rel_path in sorted(files.keys()):
        lines.append(f"file:{rel_path}:{files[rel_path].lower()}")
    return ("\n".join(lines) + "\n").encode("utf-8")


def normalize_private_key_pem(raw_key: str) -> str:
    stripped = (raw_key or "").strip()
    if not stripped:
        raise ValueError("Empty ECDSA private key")
    if "-----BEGIN " in stripped:
        return stripped if stripped.endswith("\n") else stripped + "\n"
    compact = "".join(stripped.split())
    try:
        base64.b64decode(compact, validate=True)
    except Exception as exc:
        raise ValueError("Invalid Base64 in ECDSA private key") from exc
    wrapped = "\n".join(compact[i : i + 64] for i in range(0, len(compact), 64))
    return f"-----BEGIN PRIVATE KEY-----\n{wrapped}\n-----END PRIVATE KEY-----\n"


def normalize_public_key_pem(raw_key: str) -> str:
    stripped = (raw_key or "").strip()
    if not stripped:
        raise ValueError("Empty ECDSA public key")
    if "-----BEGIN PUBLIC KEY-----" in stripped:
        return stripped if stripped.endswith("\n") else stripped + "\n"
    compact = "".join(stripped.split())
    try:
        base64.b64decode(compact, validate=True)
    except Exception as exc:
        raise ValueError("Invalid Base64 in ECDSA public key") from exc
    wrapped = "\n".join(compact[i : i + 64] for i in range(0, len(compact), 64))
    return f"-----BEGIN PUBLIC KEY-----\n{wrapped}\n-----END PUBLIC KEY-----\n"


def sign_package(
    zip_path: Path,
    tag: str,
    private_key_raw: str,
    key_id: str = "v1",
) -> dict:
    if not KEY_ID_RE.fullmatch(key_id):
        raise ValueError(f"Invalid key-id: {key_id!r}")
    if not zip_path.is_file():
        raise FileNotFoundError(f"Package not found: {zip_path}")

    package_name = zip_path.name
    package_size = zip_path.stat().st_size
    package_sha256 = sha256_file(zip_path)
    files = hash_zip_required_files(zip_path)
    payload = build_canonical_payload(
        key_id, tag, package_name, package_size, package_sha256, files
    )

    openssl = find_openssl()
    priv_pem = normalize_private_key_pem(private_key_raw)
    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = Path(tmp)
        priv_path = tmp_dir / "priv.pem"
        payload_path = tmp_dir / "payload.txt"
        sig_path = tmp_dir / "sig.der"
        priv_path.write_text(priv_pem, encoding="ascii")
        try:
            os.chmod(priv_path, 0o600)
        except OSError:
            pass
        payload_path.write_bytes(payload)
        proc = subprocess.run(
            [
                openssl,
                "dgst",
                "-sha256",
                "-sign",
                str(priv_path),
                "-out",
                str(sig_path),
                str(payload_path),
            ],
            capture_output=True,
            text=True,
            timeout=30,
        )
        if proc.returncode != 0:
            detail = (proc.stderr or proc.stdout).strip() or f"exit {proc.returncode}"
            raise RuntimeError(f"openssl signing failed: {detail}")
        sig_b64 = base64.b64encode(sig_path.read_bytes()).decode("ascii")

    return {
        "version": SIGNATURE_VERSION,
        "algorithm": SIGNATURE_ALGORITHM,
        "keyId": key_id,
        "tag": tag,
        "package": {
            "name": package_name,
            "size": package_size,
            "sha256": package_sha256,
        },
        "files": {k: files[k] for k in sorted(files)},
        "signature": sig_b64,
    }


def verify_package(
    zip_path: Path,
    sig_doc: dict,
    tag: str,
    public_key_raw: str,
) -> None:
    if sig_doc.get("version") != SIGNATURE_VERSION:
        raise ValueError(f"Unsupported signature version: {sig_doc.get('version')!r}")
    if sig_doc.get("algorithm") != SIGNATURE_ALGORITHM:
        raise ValueError(f"Unsupported signature algorithm: {sig_doc.get('algorithm')!r}")
    key_id = sig_doc.get("keyId")
    if not isinstance(key_id, str) or not KEY_ID_RE.fullmatch(key_id):
        raise ValueError(f"Invalid keyId: {key_id!r}")
    if sig_doc.get("tag") != tag:
        raise ValueError(f"Tag mismatch: {sig_doc.get('tag')!r} != {tag!r}")

    pkg = sig_doc.get("package")
    if not isinstance(pkg, dict):
        raise ValueError("Missing package section in signature document")
    actual_size = zip_path.stat().st_size
    actual_sha256 = sha256_file(zip_path)
    if pkg.get("name") != zip_path.name:
        raise ValueError(f"Package name mismatch: {pkg.get('name')!r} != {zip_path.name!r}")
    if int(pkg.get("size", -1)) != actual_size:
        raise ValueError(f"Package size mismatch: {pkg.get('size')!r} != {actual_size}")
    if not isinstance(pkg.get("sha256"), str) or pkg["sha256"].lower() != actual_sha256:
        raise ValueError("Package SHA-256 mismatch")

    files = sig_doc.get("files")
    if not isinstance(files, dict):
        raise ValueError("Missing files section in signature document")
    actual_files = hash_zip_required_files(zip_path)
    normalized_files: dict[str, str] = {}
    for rel_path, expected_hex in files.items():
        if not isinstance(rel_path, str) or not isinstance(expected_hex, str):
            raise ValueError("Invalid file hash entry")
        if not SHA256_HEX_RE.fullmatch(expected_hex):
            raise ValueError(f"Invalid SHA-256 hex for {rel_path}")
        normalized_files[rel_path] = expected_hex.lower()
    for required in REQUIRED_SIGNED_FILES:
        if normalized_files.get(required) != actual_files[required]:
            raise ValueError(f"Signed file SHA-256 mismatch for {required}")

    sig_b64 = sig_doc.get("signature")
    if not isinstance(sig_b64, str) or not sig_b64.strip():
        raise ValueError("Missing signature value")
    sig_bytes = base64.b64decode(sig_b64.strip(), validate=True)

    payload = build_canonical_payload(
        key_id, tag, zip_path.name, actual_size, actual_sha256, normalized_files
    )
    openssl = find_openssl()
    pub_pem = normalize_public_key_pem(public_key_raw)
    with tempfile.TemporaryDirectory() as tmp:
        tmp_dir = Path(tmp)
        pub_path = tmp_dir / "pub.pem"
        payload_path = tmp_dir / "payload.txt"
        sig_path = tmp_dir / "sig.der"
        pub_path.write_text(pub_pem, encoding="ascii")
        payload_path.write_bytes(payload)
        sig_path.write_bytes(sig_bytes)
        proc = subprocess.run(
            [
                openssl,
                "dgst",
                "-sha256",
                "-verify",
                str(pub_path),
                "-signature",
                str(sig_path),
                str(payload_path),
            ],
            capture_output=True,
            text=True,
            timeout=30,
        )
        if proc.returncode != 0:
            detail = (proc.stderr or proc.stdout).strip() or f"exit {proc.returncode}"
            raise ValueError(f"ECDSA signature verification failed: {detail}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    subparsers = parser.add_subparsers(dest="command", required=True)

    sign_parser = subparsers.add_parser("sign", help="Sign a Windows release ZIP")
    sign_parser.add_argument("--zip", type=Path, required=True)
    sign_parser.add_argument("--tag", required=True)
    sign_parser.add_argument("--key-id", default="v1")
    sign_parser.add_argument("--output", type=Path, required=True)
    sign_parser.add_argument("--private-key-stdin", action="store_true")

    verify_parser = subparsers.add_parser("verify", help="Verify a Windows release ZIP signature")
    verify_parser.add_argument("--zip", type=Path, required=True)
    verify_parser.add_argument("--sig", type=Path, required=True)
    verify_parser.add_argument("--tag", required=True)
    verify_parser.add_argument("--public-key", default=None)

    args = parser.parse_args()
    if args.command == "sign":
        private_key = (
            sys.stdin.read()
            if args.private_key_stdin
            else os.environ.get("WINDOWS_UPDATE_SIGNING_PRIVATE_KEY", "")
        )
        sig_doc = sign_package(args.zip, args.tag, private_key, key_id=args.key_id)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(sig_doc, indent=2) + "\n", encoding="utf-8")
        print(f"Signed {args.zip.name} -> {args.output.name} (keyId={args.key_id})")
        return 0

    if args.command == "verify":
        public_key = args.public_key or os.environ.get("WINDOWS_UPDATE_SIGNING_PUBLIC_KEY", "")
        sig_doc = json.loads(args.sig.read_text(encoding="utf-8"))
        verify_package(args.zip, sig_doc, args.tag, public_key)
        print(f"Verified ECDSA signature for {args.zip.name} (keyId={sig_doc['keyId']})")
        return 0

    return 1


if __name__ == "__main__":
    raise SystemExit(main())
