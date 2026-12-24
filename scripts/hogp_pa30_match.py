#!/usr/bin/env python3
# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only
"""Reconstruct full HidOverGatt DLLs from PA30 deltas using locally cached real PE DLLs.

Microsoft cumulative updates carry microsoft.bluetooth.profiles.hidovergatt.dll as a
3-7 KB PA30 (MSDelta) differential block. DELTA_HEADER_INFO records TargetSize and
TargetHash (MD5) but no baseline hash. Empirically ApplyDeltaB does not need the exact
baseline: any real PE DLL of similar size and layout can serve as the source, and the
output is accepted only when its MD5 matches TargetHash.

Usage:
    python3 scripts/hogp_pa30_match.py <source-dir> <patch-dir> [<patch-dir> ...]

<source-dir> is the directory of real PE DLLs (default: %TEMP%/hogp-layout-cache).
Newly reconstructed DLLs are written back into <source-dir> and fed into subsequent
rounds, so one solved delta can unlock another.

Windows only (uses msdelta.dll). See docs/hogp-layout-gaps.md for the full workflow.
"""

from __future__ import annotations

import ctypes
import glob
import hashlib
import json
import sys
import tempfile
from ctypes import wintypes as wt
from pathlib import Path

from hogp_layout_tool import load_winbindex


class DELTA_INPUT(ctypes.Structure):
    _fields_ = [("lpcStart", ctypes.c_void_p), ("uSize", ctypes.c_size_t), ("Editable", wt.BOOL)]


class DELTA_OUTPUT(ctypes.Structure):
    _fields_ = [("lpStart", ctypes.c_void_p), ("uSize", ctypes.c_size_t)]


msdelta = ctypes.WinDLL("msdelta.dll")
msdelta.ApplyDeltaB.argtypes = [wt.DWORD, DELTA_INPUT, DELTA_INPUT, ctypes.POINTER(DELTA_OUTPUT)]
msdelta.ApplyDeltaB.restype = wt.DWORD
msdelta.GetDeltaInfoB.argtypes = [DELTA_INPUT, ctypes.c_void_p]
msdelta.GetDeltaInfoB.restype = wt.DWORD
msdelta.DeltaFree.argtypes = [ctypes.c_void_p]

MAX_SIZE_DELTA = 262144
MAX_ROUNDS = 8


def load_pool(source_dir: Path) -> dict[str, bytes]:
    pool: dict[str, bytes] = {}
    for f in sorted(source_dir.glob("*.dll")):
        data = f.read_bytes()
        if data.startswith(b"MZ"):
            pool.setdefault(hashlib.sha256(data).hexdigest(), data)
    return pool


def load_patches(patch_dirs: list[str]) -> list[tuple[str, ctypes.Array, DELTA_INPUT, int, str]]:
    """Return [(name, buffer, DELTA_INPUT, target_size, target_md5)] for unique PA30 files."""
    patches = []
    seen: set[tuple[str, int, str]] = set()
    for d in patch_dirs:
        for path in sorted(glob.glob(d + "/**/*.bin", recursive=True)):
            raw = Path(path).read_bytes()
            data = raw[4:] if raw[4:8] == b"PA30" else raw
            if data[:4] != b"PA30":
                continue  # 4-byte CAB CRC prefix followed by PA30 signature
            buf = ctypes.create_string_buffer(128)
            d_buf = ctypes.create_string_buffer(data)
            di = DELTA_INPUT(ctypes.addressof(d_buf), len(data), 0)
            if not msdelta.GetDeltaInfoB(di, buf):
                continue
            b = buf.raw
            target_size = int.from_bytes(b[24:32], "little")
            hash_size = int.from_bytes(b[44:48], "little")
            target_md5 = b[48:48 + hash_size].hex()
            key = (target_md5, target_size, hashlib.sha256(data).hexdigest())
            if key in seen:
                continue
            seen.add(key)
            patches.append((Path(path).stem[:12], d_buf, di, target_size, target_md5))
    return patches


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__, file=sys.stderr)
        return 2
    source_dir = Path(sys.argv[1])
    if not source_dir.is_dir():
        print(f"source directory not found: {source_dir}", file=sys.stderr)
        return 2
    cache = Path(tempfile.gettempdir()) / "hogp-layout-cache"
    index = load_winbindex(cache) if (cache / "winbindex-hogp.json.gz").exists() else {}
    by_md5 = {v["fileInfo"].get("md5"): v["fileInfo"].get("version", "") for v in index.values()}

    pool = load_pool(source_dir)
    patches = load_patches(sys.argv[2:])
    print(f"pool={len(pool)} unique_patches={len(patches)}", flush=True)
    solved: set[str] = set()

    for round_no in range(1, MAX_ROUNDS + 1):
        added = 0
        print(f"--- round {round_no} ---", flush=True)
        for name, _d_buf, di, target_size, target_md5 in patches:
            if target_md5 in solved or any(hashlib.md5(v).hexdigest() == target_md5 for v in pool.values()):
                solved.add(target_md5)
                continue
            for sh, sdata in list(pool.items()):
                if abs(len(sdata) - target_size) > MAX_SIZE_DELTA:
                    continue
                s = ctypes.create_string_buffer(sdata)
                si = DELTA_INPUT(ctypes.addressof(s), len(sdata), 0)
                out = DELTA_OUTPUT()
                ok = msdelta.ApplyDeltaB(0, si, di, ctypes.byref(out))
                if ok and out.uSize:
                    result = ctypes.string_at(out.lpStart, out.uSize)
                    if hashlib.md5(result).hexdigest() == target_md5:
                        nsha = hashlib.sha256(result).hexdigest()
                        if nsha not in pool:
                            pool[nsha] = result
                            (source_dir / (nsha + ".dll")).write_bytes(result)
                            added += 1
                            print(f"  NEW {name} src={sh[:12]} -> {nsha[:12]} "
                                  f"md5={target_md5} {by_md5.get(target_md5, '?')} "
                                  f"size={len(result)}", flush=True)
                        solved.add(target_md5)
                    msdelta.DeltaFree(out.lpStart)
                    if target_md5 in solved:
                        break
                elif out.lpStart:
                    msdelta.DeltaFree(out.lpStart)
        if not added:
            break
    print(f"final pool={len(pool)} solved={len(solved)}/{len(patches)}", flush=True)
    for name, _d_buf, _di, target_size, target_md5 in patches:
        if target_md5 not in solved:
            print(f"  UNSOLVED {name} md5={target_md5} size={target_size} "
                  f"winbindex={by_md5.get(target_md5, '?')}", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
