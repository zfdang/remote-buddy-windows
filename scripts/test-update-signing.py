#!/usr/bin/env python3
"""Unit tests for scripts/sign-windows-update.py."""

from __future__ import annotations

import base64
import importlib.util
from pathlib import Path
import subprocess
import tempfile
import unittest
import zipfile


def load_module():
    path = Path(__file__).with_name("sign-windows-update.py")
    spec = importlib.util.spec_from_file_location("sign_windows_update", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


signer = load_module()


class SignWindowsUpdateTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.tag = "v26-12-28.540"
        self.openssl = signer.find_openssl()

        self.priv_path = self.root / "priv.pem"
        self.pub_der_path = self.root / "pub.der"
        subprocess.run(
            [
                self.openssl,
                "genpkey",
                "-algorithm",
                "EC",
                "-pkeyopt",
                "ec_paramgen_curve:P-256",
                "-out",
                str(self.priv_path),
            ],
            check=True,
            capture_output=True,
        )
        subprocess.run(
            [
                self.openssl,
                "pkey",
                "-in",
                str(self.priv_path),
                "-pubout",
                "-outform",
                "DER",
                "-out",
                str(self.pub_der_path),
            ],
            check=True,
            capture_output=True,
        )
        self.private_key_pem = self.priv_path.read_text(encoding="ascii")
        self.public_key_b64 = base64.b64encode(self.pub_der_path.read_bytes()).decode("ascii")

    def _make_zip(self, exe_bytes: bytes = b"exe-bytes", dll_bytes: bytes = b"dll-bytes") -> Path:
        zip_path = self.root / f"Remote_Buddy_Windows_{self.tag}_x64.zip"
        with zipfile.ZipFile(zip_path, "w") as archive:
            archive.writestr("RemoteBuddy.App.exe", exe_bytes)
            archive.writestr("RemoteBuddyHidTap.dll", dll_bytes)
        return zip_path

    def test_sign_and_verify_roundtrip(self):
        zip_path = self._make_zip()
        sig_doc = signer.sign_package(zip_path, self.tag, self.private_key_pem, key_id="v1")
        signer.verify_package(zip_path, sig_doc, self.tag, self.public_key_b64)

        self.assertEqual(sig_doc["version"], 1)
        self.assertEqual(sig_doc["algorithm"], "ecdsa-p256-sha256")
        self.assertEqual(sig_doc["keyId"], "v1")
        self.assertEqual(sorted(sig_doc["files"].keys()), ["RemoteBuddy.App.exe", "RemoteBuddyHidTap.dll"])

    def test_verify_rejects_tampered_signature_tag_or_binary(self):
        zip_path = self._make_zip()
        sig_doc = signer.sign_package(zip_path, self.tag, self.private_key_pem, key_id="v1")

        bad_sig = {**sig_doc, "signature": base64.b64encode(b"tampered").decode("ascii")}
        with self.assertRaisesRegex(ValueError, "verification failed"):
            signer.verify_package(zip_path, bad_sig, self.tag, self.public_key_b64)

        with self.assertRaisesRegex(ValueError, "Tag mismatch"):
            signer.verify_package(zip_path, sig_doc, "v26-12-28.541", self.public_key_b64)

        tampered_zip = self._make_zip(exe_bytes=b"exe-bytes", dll_bytes=b"evil-dll")
        with self.assertRaisesRegex(ValueError, "Package (size|SHA-256) mismatch"):
            signer.verify_package(tampered_zip, sig_doc, self.tag, self.public_key_b64)


if __name__ == "__main__":
    unittest.main()
