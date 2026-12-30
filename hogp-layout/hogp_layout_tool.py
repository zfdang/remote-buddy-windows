#!/usr/bin/env python3
# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only
"""Inspect and maintain HidOverGattLayouts.cs entries.

Given a microsoft.bluetooth.profiles.hidovergatt.dll (x64), the tool resolves the
exact RVA of HogpGattAdapter::OnReportValueChanged from Microsoft's public PDB
(no guessing, no IDA/Ghidra required) and gathers disassembly evidence for the
6-byte Bluetooth MAC offset inside the adapter object.

Usage:
    python3 hogp-layout/hogp_layout_tool.py probe <dll> [--pdb <pdb>] [--json]
    python3 hogp-layout/hogp_layout_tool.py fetch <sha256> [--dir <cache-dir>] [--insider]
    python3 hogp-layout/hogp_layout_tool.py sync [--cache <cache-dir>] [--branch 19041] [--insider]
    python3 hogp-layout/hogp_layout_tool.py emit <probe.json> [<probe.json> ...]

Dependencies: Python 3.10+ standard library. `capstone` is optional and only
used to suggest the MAC address offset; RVA resolution works without it.

See hogp-layout/maintenance.md for the full maintenance procedure.
"""

from __future__ import annotations

import argparse
import gzip
import hashlib
import json
import os
import re
import struct
import sys
import tempfile
import urllib.request
import uuid
from collections import Counter
from pathlib import Path

MSDL = "https://msdl.microsoft.com/download/symbols"
WINBINDEX = "https://winbindex.m417z.com/data/by_filename_compressed/microsoft.bluetooth.profiles.hidovergatt.dll.json.gz"
WINBINDEX_INSIDER = "https://m417z.com/winbindex-data-insider/by_filename_compressed"
TARGET_FILE = "microsoft.bluetooth.profiles.hidovergatt.dll"
IMAGE_FILE_MACHINE_AMD64 = 0x8664
IMAGE_FILE_MACHINE_ARM64 = 0xAA64
MSF_MAGIC = b"Microsoft C/C++ MSF 7.00\r\n\x1aDS\x00\x00\x00"
SYMBOL_NAME_NEEDLE = b"OnReportValueChanged@HogpGattAdapter@"
GET_ADDR_SYMBOL_NEEDLE = b"GetRemoteDeviceAddress@HogpGattAdapter@"
ARCH_MACHINES = {"x64": IMAGE_FILE_MACHINE_AMD64, "arm64": IMAGE_FILE_MACHINE_ARM64}
MACHINE_ARCHES = {v: k for k, v in ARCH_MACHINES.items()}
LAYOUT_FILE = "src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs"
LAYOUT_LINE = re.compile(
    r'^\s*\["([0-9a-fA-F]{64})"\]\s*=\s*new\(0x([0-9A-Fa-f]+),\s*(\d+),\s*("[^"]*"|null)\),?\s*(?://.*)?$',
    re.MULTILINE,
)


def repo_root() -> Path:
    return Path(__file__).resolve().parent.parent


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def download(url: str, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    req = urllib.request.Request(url, headers={"User-Agent": "remote-buddy-hogp-layout-tool"})
    with urllib.request.urlopen(req, timeout=60) as resp, dest.open("wb") as out:
        while True:
            chunk = resp.read(1 << 16)
            if not chunk:
                break
            out.write(chunk)


def pe_machine(data: bytes) -> int:
    if data[:2] != b"MZ":
        raise ValueError("not a PE file")
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        raise ValueError("missing PE signature")
    return struct.unpack_from("<H", data, pe + 4)[0]


def parse_pe(data: bytes) -> tuple[list[dict], dict | None]:
    if data[:2] != b"MZ":
        raise ValueError("not a PE file")
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        raise ValueError("missing PE signature")
    nsec = struct.unpack_from("<H", data, pe + 6)[0]
    optsz = struct.unpack_from("<H", data, pe + 20)[0]
    opt = pe + 24
    magic = struct.unpack_from("<H", data, opt)[0]
    dd = opt + (112 if magic == 0x20B else 96)
    secs = []
    for i in range(nsec):
        o = opt + optsz + i * 40
        name = data[o:o + 8].rstrip(b"\0").decode("ascii", "ignore")
        vsize, vaddr, rsize, rptr = struct.unpack_from("<IIII", data, o + 8)
        secs.append({"name": name, "vaddr": vaddr, "vsize": vsize, "rptr": rptr, "rsize": rsize})

    debug_rva, debug_size = struct.unpack_from("<II", data, dd + 6 * 8)
    debug_off = rva_to_offset(secs, debug_rva)
    cv = None
    if debug_off is not None:
        for i in range(debug_size // 28):
            _, _, _, _, typ, sz, _, ptr = struct.unpack_from("<IIHHIIII", data, debug_off + i * 28)
            if typ != 2:
                continue
            rec = data[ptr:ptr + sz]
            if rec[:4] == b"RSDS":
                guid = uuid.UUID(bytes_le=rec[4:20])
                age = struct.unpack_from("<I", rec, 20)[0]
                pdb_name = rec[24:].split(b"\0")[0].decode("utf-8", "replace")
                cv = {"guid": guid, "age": age, "pdb_name": pdb_name}
                break
    return secs, cv


def rva_to_offset(secs: list[dict], rva: int) -> int | None:
    for s in secs:
        if s["vaddr"] <= rva < s["vaddr"] + max(s["vsize"], s["rsize"]):
            return s["rptr"] + (rva - s["vaddr"])
    return None


class MsfPdb:
    """Minimal MSF 7.0 reader for the DBI symbol record stream."""

    def __init__(self, data: bytes):
        self.data = data
        if data[:32] != MSF_MAGIC:
            raise ValueError("not an MSF 7.0 PDB")
        self.block_size, _, _, dir_bytes, _, block_map_block = struct.unpack_from("<6I", data, 32)
        bs = self.block_size
        map_blocks = (dir_bytes + bs - 1) // bs
        dir_blocks = struct.unpack_from("<%dI" % map_blocks, data, block_map_block * bs)
        directory = b"".join(data[b * bs:(b + 1) * bs] for b in dir_blocks)[:dir_bytes]
        count = struct.unpack_from("<I", directory, 0)[0]
        sizes = struct.unpack_from("<%dI" % count, directory, 4)
        off = 4 + 4 * count
        self.blocks = []
        for size in sizes:
            n = 0 if size in (0, 0xFFFFFFFF) else (size + bs - 1) // bs
            self.blocks.append(struct.unpack_from("<%dI" % n, directory, off))
            off += 4 * n
        self.sizes = sizes

    def stream(self, index: int) -> bytes:
        if index >= len(self.sizes) or self.sizes[index] in (0, 0xFFFFFFFF):
            return b""
        bs = self.block_size
        return b"".join(self.data[b * bs:(b + 1) * bs] for b in self.blocks[index])[:self.sizes[index]]


def resolve_pdb_symbols(pdb_data: bytes, secs: list[dict]) -> tuple[int | None, int | None]:
    pdb = MsfPdb(pdb_data)
    dbi = pdb.stream(3)
    if len(dbi) < 64:
        raise ValueError("PDB DBI stream missing")
    symrec_index = struct.unpack_from("<H", dbi, 20)[0]
    syms = pdb.stream(symrec_index)
    on_report = None
    get_addr = None
    i = 0
    while i + 4 <= len(syms):
        rec_len, kind = struct.unpack_from("<HH", syms, i)
        if rec_len < 4:
            break
        if kind == 0x110E:  # S_PUB32
            _, offset, segment = struct.unpack_from("<IIH", syms, i + 4)
            name = syms[i + 14:i + 2 + rec_len].split(b"\0")[0]
            if 0 < segment <= len(secs):
                if SYMBOL_NAME_NEEDLE in name:
                    on_report = secs[segment - 1]["vaddr"] + offset
                elif GET_ADDR_SYMBOL_NEEDLE in name:
                    get_addr = secs[segment - 1]["vaddr"] + offset
        i += rec_len + 2
    return on_report, get_addr


def resolve_on_report_value_changed_rva(pdb_data: bytes, secs: list[dict]) -> int | None:
    on_report, _ = resolve_pdb_symbols(pdb_data, secs)
    return on_report


def infer_arm64_mac_offset(data: bytes, secs: list[dict], on_report_rva: int, get_addr_rva: int | None) -> dict:
    if get_addr_rva is not None:
        off = rva_to_offset(secs, get_addr_rva)
        if off is not None and off + 24 <= len(data):
            words = struct.unpack_from("<6I", data, off)
            for w in words:
                # LDR X0, [X0, #imm] (64-bit unsigned scaled offset)
                if (w & 0xFFC003FF) == 0xF9400000:
                    disp = ((w >> 10) & 0xFFF) * 8
                    return {
                        "mac_offset_source": "GetRemoteDeviceAddress",
                        "mac_offset_suggested": disp,
                    }
                if w in (0xD65F03C0, 0xD65F0BFF):  # RET / RETAA
                    break

    off = rva_to_offset(secs, on_report_rva)
    counts: Counter[int] = Counter()
    if off is not None and off + 1024 <= len(data):
        words = struct.unpack_from("<256I", data, off)
        this_regs = {0}
        for idx, w in enumerate(words):
            if (w & 0xFFE0FFE0) == 0xAA0003E0:  # MOV Xd, Xm
                xm, xd = (w >> 16) & 31, w & 31
                if xm in this_regs and idx < 25:
                    this_regs.add(xd)
            if (w & 0xFFC00000) == 0xF9400000:  # LDR Xt, [Xn, #imm]
                rn = (w >> 5) & 31
                disp = ((w >> 10) & 0xFFF) * 8
                if rn in this_regs and disp > 0:
                    counts[disp] += 1
            if w in (0xD65F03C0, 0xD65F0BFF) and idx > 10:
                break
    candidates = {d: n for d, n in counts.items() if d in (8, 24)}
    suggested = max(candidates, key=candidates.get) if candidates else None
    return {
        "mac_offset_source": "OnReportValueChanged_disasm",
        "mac_offset_candidates": {str(k): v for k, v in sorted(counts.items())},
        "mac_offset_suggested": suggested,
    }


def resolve_from_pdb(dll_path: Path, pdb_path: Path | None) -> dict:
    data = dll_path.read_bytes()
    machine = pe_machine(data)
    arch = MACHINE_ARCHES.get(machine)
    if arch is None:
        raise ValueError(f"unsupported PE machine 0x{machine:04X}; expected x64 (0x8664) or arm64 (0xAA64)")
    sha = hashlib.sha256(data).hexdigest()
    secs, cv = parse_pe(data)
    if cv is None:
        raise ValueError("DLL has no RSDS CodeView record")

    own_pdb = pdb_path is None
    if own_pdb:
        guid_hex = cv["guid"].hex.upper() + format(cv["age"], "X")
        name = cv["pdb_name"]
        url = f"{MSDL}/{name}/{guid_hex}/{name}"
        pdb_path = Path(tempfile.gettempdir()) / f"hogp-{sha[:12]}.pdb"
        if not pdb_path.exists() or pdb_path.stat().st_size == 0:
            download(url, pdb_path)

    rva, get_addr_rva = resolve_pdb_symbols(pdb_path.read_bytes(), secs)
    if rva is None:
        raise ValueError("HogpGattAdapter::OnReportValueChanged symbol not found in PDB")

    result = {
        "sha256": sha,
        "arch": arch,
        "rva": f"0x{rva:X}",
        "pdb_guid": str(cv["guid"]),
        "pdb_age": cv["age"],
        "pdb_name": cv["pdb_name"],
        "pdb_source": "downloaded" if own_pdb else str(pdb_path),
    }
    if arch == "arm64":
        result.update(infer_arm64_mac_offset(data, secs, rva, get_addr_rva))
    else:
        evidence = infer_mac_offset(data, secs, rva)
        if evidence:
            result.update(evidence)
    return result


def infer_mac_offset(data: bytes, secs: list[dict], rva: int) -> dict | None:
    try:
        from capstone import CS_ARCH_X86, CS_MODE_64, Cs
    except ImportError:
        return None

    off = rva_to_offset(secs, rva)
    if off is None:
        return None
    md = Cs(CS_ARCH_X86, CS_MODE_64)
    md.detail = True
    insns = list(md.disasm(data[off:off + 0x400], rva))
    # Track which register receives `this` (rcx) at function entry.
    this_regs = {"rcx"}
    for ins in insns[:32]:
        if ins.mnemonic == "mov" and ins.op_str.startswith("rcx, "):
            this_regs.add(ins.op_str.split(", ", 1)[1])
        elif ins.mnemonic == "mov" and ins.op_str.endswith(", rcx"):
            this_regs.add(ins.op_str.split(", ")[0])
        if ins.mnemonic.startswith("j") or ins.mnemonic == "call":
            break
    displacements = Counter()
    for ins in insns:
        for op in ins.operands:
            if op.type == 3 and op.mem.base and op.mem.disp:
                base = ins.reg_name(op.mem.base)
                if base in this_regs and op.mem.disp > 0:
                    displacements[op.mem.disp] += 1
    # Known layouts use 8 or 24; prefer whichever appears in this function.
    candidates = {d: n for d, n in displacements.items() if d in (8, 24)}
    suggested = max(candidates, key=candidates.get) if candidates else None
    return {
        "mac_offset_candidates": {str(k): v for k, v in sorted(displacements.items())},
        "mac_offset_suggested": suggested,
    }


def djb2_hash(text: str) -> int:
    """Match winbindex.js!djb2Hash for Insider dataset sharding."""
    h = 5381
    for ch in text:
        h = ((h << 5) + h + ord(ch)) & 0xFFFFFFFF
    return h


def insider_index_url(name: str = TARGET_FILE) -> str:
    shard = f"{djb2_hash(name) & 0xFF:02x}"
    return f"{WINBINDEX_INSIDER}/{shard}/{name}.json.gz"


def load_winbindex(cache: Path, insider: bool = False) -> dict:
    path = cache / ("winbindex-hogp-insider.json.gz" if insider else "winbindex-hogp.json.gz")
    if not path.exists():
        download(insider_index_url() if insider else WINBINDEX, path)
    with gzip.open(path, "rb") as f:
        return json.load(f)


def msdl_symbol_url(name: str, timestamp: int, virtual_size: int) -> str:
    return f"{MSDL}/{name}/{timestamp:08X}{virtual_size:X}/{name}"


def msdl_candidate_urls(fi: dict, name: str = TARGET_FILE, limit: int = 256) -> list[str]:
    """Build MSDL URL candidates matching winbindex.js!makeSymbolServerUrl / onMultiDownloadClick.

    Entries with virtualSize produce one exact URL. Entries indexed with limited
    information instead expose size + last-section rift table fields; SizeOfImage
    is then derived in 0x1000 steps down to lastSectionVirtualAddress + 0x1000
    (DeltaDownloader algorithm) and each candidate must be SHA-256 checked.
    """
    ts = fi.get("timestamp")
    if ts is None:
        return []
    if fi.get("virtualSize"):
        return [msdl_symbol_url(name, ts, fi["virtualSize"])]
    size = fi.get("size")
    raw_ptr = fi.get("lastSectionPointerToRawData")
    vaddr = fi.get("lastSectionVirtualAddress")
    if size is None or raw_ptr is None or vaddr is None:
        return []
    page = 0x1000
    mapped = lambda n: ((n + page - 1) // page) * page
    size_of_image = mapped(vaddr + (size - raw_ptr))
    lowest = vaddr + page
    candidates = [msdl_symbol_url(name, ts, s) for s in range(size_of_image, lowest - 1, -page)]
    return candidates[:limit]


def resolve_by_sha256(index: dict, sha: str, source: str = "Winbindex") -> dict:
    entry = index.get(sha.lower())
    if entry is None:
        raise KeyError(f"SHA-256 {sha} not found in {source} index")
    fi = entry["fileInfo"]
    machine = fi.get("machineType")
    if machine is not None and machine not in MACHINE_ARCHES:
        raise ValueError(f"SHA-256 {sha} is PE machine 0x{machine:04X}, not x64 (0x8664) or arm64 (0xAA64)")
    urls = msdl_candidate_urls(fi)
    if not urls:
        raise ValueError(f"SHA-256 {sha} has no MSDL URL candidates in {source} index")
    return {
        "url": urls[0],
        "candidate_urls": urls,
        "arch": MACHINE_ARCHES.get(machine, "x64"),
        "version": fi.get("version"),
        "size": fi.get("size"),
        "windows": entry.get("windowsVersions", {}),
        "source": source,
    }


def download_verified(sha: str, urls: list[str], dest: Path) -> str:
    """Try candidate MSDL URLs until the downloaded PE matches the target SHA-256."""
    last_error = "no candidates"
    for url in urls:
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "remote-buddy-hogp-layout-tool"})
            with urllib.request.urlopen(req, timeout=60) as resp:
                data = resp.read()
        except Exception as e:
            last_error = f"{url}: {e}"
            continue
        if data.startswith(b"MZ") and hashlib.sha256(data).hexdigest() == sha.lower():
            dest.parent.mkdir(parents=True, exist_ok=True)
            dest.write_bytes(data)
            return url
        last_error = f"{url}: MSDL key collision or non-PE ({len(data)} bytes)"
    raise ValueError(last_error)


def read_layouts(path: Path) -> dict[str, tuple[int, int, str | None]]:
    text = path.read_text(encoding="utf-8")
    out = {}
    for sha, rva, offset, ver in LAYOUT_LINE.findall(text):
        out[sha.lower()] = (int(rva, 16), int(offset), None if ver == "null" else ver.strip('"'))
    return out


def cmd_probe(args: argparse.Namespace) -> int:
    result = resolve_from_pdb(Path(args.dll), Path(args.pdb) if args.pdb else None)
    known = read_layouts(repo_root() / LAYOUT_FILE)
    entry = known.get(result["sha256"])
    result["existing_layout"] = (
        {"rva": f"0x{entry[0]:X}", "address_offset": entry[1], "build_version": entry[2]}
        if entry else None
    )
    if args.json:
        print(json.dumps(result, indent=2, ensure_ascii=False))
    else:
        print(f"sha256          : {result['sha256']}")
        print(f"RVA             : {result['rva']}  (from {result['pdb_name']})")
        print(f"PDB             : {result['pdb_guid']} age={result['pdb_age']}")
        if result.get("mac_offset_suggested") is not None:
            print(f"MAC offset hint : {result['mac_offset_suggested']}  (verify with disassembly)")
        elif "mac_offset_candidates" not in result:
            print("MAC offset hint : unavailable (install capstone or inspect manually)")
        print(f"already in table: {result['existing_layout'] or 'NO'}")
    return 0


def cmd_fetch(args: argparse.Namespace) -> int:
    cache = Path(args.dir)
    cache.mkdir(parents=True, exist_ok=True)
    sha = args.sha256.lower()
    sources = [("Winbindex Insider", True)] if args.insider else [
        ("Winbindex x64", False), ("Winbindex Insider", True)
    ]
    info = None
    for label, is_insider in sources:
        index = load_winbindex(cache, insider=is_insider)
        if sha in index:
            try:
                info = resolve_by_sha256(index, sha, source=label)
            except ValueError as e:
                print(f"ERROR: {e}", file=sys.stderr)
                return 1
            break
    if info is None:
        print(f"ERROR: SHA-256 {sha} not found in {' or '.join(s[0] for s in sources)}", file=sys.stderr)
        return 1
    dll = cache / f"{sha}.dll"
    if not dll.exists() or sha256_file(dll) != sha:
        try:
            matched_url = download_verified(sha, info["candidate_urls"], dll)
        except ValueError as e:
            print(f"ERROR: {e}", file=sys.stderr)
            dll.unlink(missing_ok=True)
            return 1
    else:
        matched_url = "(cached locally)"
    print(f"DLL   : {dll}")
    print(f"ver   : {info['version'] or '(no version)'}")
    print(f"index : {info['source']}")
    print(f"source: {matched_url}")
    try:
        result = resolve_from_pdb(dll, None)
    except Exception as e:
        print(f"ERROR: PDB resolution failed: {e}", file=sys.stderr)
        return 1
    print(f"RVA   : {result['rva']}")
    if result.get("mac_offset_suggested") is not None:
        print(f"offset: {result['mac_offset_suggested']} (verify)")
    probe_json = cache / f"{sha}.probe.json"
    result["build_version"] = (info["version"] or "").split(" (")[0] or None
    result["winbindex_source"] = info["source"]
    result["msdl_url"] = matched_url
    probe_json.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"probe : {probe_json}")
    return 0


def cmd_sync(args: argparse.Namespace) -> int:
    label = "Winbindex Insider" if args.insider else "Winbindex"
    arch = args.arch
    target_machine = ARCH_MACHINES[arch]
    index = load_winbindex(Path(args.cache), insider=args.insider)
    known = read_layouts(repo_root() / LAYOUT_FILE)
    filtered = {h: e for h, e in index.items()
                if e["fileInfo"].get("machineType", IMAGE_FILE_MACHINE_AMD64) == target_machine}
    missing = sorted(set(filtered) - set(known))
    if args.branch:
        missing = [h for h in missing if (filtered[h]["fileInfo"].get("version") or "").startswith(f"10.0.{args.branch}.")]
    print(f"{label}: {len(index)} total, {len(filtered)} {arch} | repo: {len(known)} | overlap: {len(set(filtered) & set(known))}")
    print(f"Missing ({len(missing)}):")
    for sha in missing:
        fi = index[sha]["fileInfo"]
        urls = msdl_candidate_urls(fi)
        url = urls[0] + (f" (+{len(urls) - 1} candidates)" if len(urls) > 1 else "") if urls else "(no MSDL candidates)"
        print(f"  {sha}  {fi.get('version') or '(no version)'}  {url}")
    return 0


def cmd_emit(args: argparse.Namespace) -> int:
    known = read_layouts(repo_root() / LAYOUT_FILE)
    rows = []
    for path in args.files:
        d = json.loads(Path(path).read_text(encoding="utf-8"))
        sha, rva, offset, version = (
            d["sha256"].lower(), int(d["rva"], 16), d.get("address_offset"), d.get("build_version")
        )
        if not offset:
            print(f"ERROR: no address_offset for {sha}; confirm it before emitting", file=sys.stderr)
            return 1
        if sha in known:
            print(f"skip existing: {sha}", file=sys.stderr)
            continue
        rows.append((version or "", sha, rva, int(offset)))
    for version, sha, rva, offset in sorted(rows):
        ver = f'"{version}"' if version else "null"
        note = f" // {version}" if version else ""
        print(f'            ["{sha}"] = new(0x{rva:X}, {offset}, {ver}),{note}')
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)

    p = sub.add_parser("probe", help="resolve RVA and MAC offset hint from a local DLL")
    p.add_argument("dll")
    p.add_argument("--pdb", help="use a local PDB instead of Microsoft symbol server")
    p.add_argument("--json", action="store_true")
    p.set_defaults(func=cmd_probe)

    p = sub.add_parser("fetch", help="fetch a DLL by SHA-256 from Winbindex (x64 then Insider) + MSDL, verify, and probe")
    p.add_argument("sha256")
    p.add_argument("--dir", default=str(Path(tempfile.gettempdir()) / "hogp-layout-cache"))
    p.add_argument("--insider", action="store_true", help="only search the Winbindex Insider dataset")
    p.set_defaults(func=cmd_fetch)

    p = sub.add_parser("sync", help="compare a Winbindex dataset with the built-in layout table")
    p.add_argument("--cache", default=str(Path(tempfile.gettempdir()) / "hogp-layout-cache"))
    p.add_argument("--branch", help="limit to a Windows branch, e.g. 19041 or 22621")
    p.add_argument("--arch", choices=("x64", "arm64"), default="x64", help="target PE architecture")
    p.add_argument("--insider", action="store_true", help="use the Winbindex Insider dataset")
    p.set_defaults(func=cmd_sync)

    p = sub.add_parser("emit", help="emit C# layout lines from probe JSON files")
    p.add_argument("files", nargs="+")
    p.set_defaults(func=cmd_emit)

    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main())
