#!/usr/bin/env python3
# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only
"""Harvest every Winbindex MSDL URL, keeping the ACTUAL DLL even on key collision.

`hogp_layout_tool.py fetch` intentionally rejects and deletes a download when the
MSDL key (timestamp + virtualSize) collides and returns a different DLL. For source
pool expansion those collision results are still genuine PE DLLs and useful as
ApplyDeltaB sources, so this script saves each download under its real SHA-256.

Usage:
    python3 hogp-layout/hogp_msdl_harvest.py [--cache <dir>] [--workers 6] [--insider]

Run `hogp_pa30_match.py` afterwards against the expanded pool.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import hashlib
import tempfile
import urllib.request
from pathlib import Path

from hogp_layout_tool import ARCH_MACHINES, IMAGE_FILE_MACHINE_AMD64, TARGET_FILE, load_winbindex, msdl_candidate_urls


def grab(cache: Path, item: tuple[str, str, str]) -> tuple[str, str, str, str | None, bool]:
    req_sha, url, version = item
    try:
        req = urllib.request.Request(url, headers={"User-Agent": "remote-buddy-hogp-layout-tool"})
        with urllib.request.urlopen(req, timeout=60) as resp:
            data = resp.read()
    except Exception as e:
        return (req_sha, version, "ERR", str(e)[:120], False)
    if not data.startswith(b"MZ"):
        return (req_sha, version, "NOT_PE", str(len(data)), False)
    actual = hashlib.sha256(data).hexdigest()
    dest = cache / (actual + ".dll")
    is_new = not dest.exists()
    if is_new:
        dest.write_bytes(data)
    return (req_sha, version, "EXACT" if actual == req_sha else "COLLIDE", actual, is_new)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path,
                        default=Path(tempfile.gettempdir()) / "hogp-layout-cache")
    parser.add_argument("--workers", type=int, default=6)
    parser.add_argument("--arch", choices=("x64", "arm64"), default="x64", help="target PE architecture")
    parser.add_argument("--insider", action="store_true", help="harvest the Winbindex Insider dataset")
    args = parser.parse_args()
    args.cache.mkdir(parents=True, exist_ok=True)

    target_machine = ARCH_MACHINES[args.arch]
    index = load_winbindex(args.cache, insider=args.insider)
    items = []
    for sha, entry in index.items():
        fi = entry["fileInfo"]
        if fi.get("machineType", IMAGE_FILE_MACHINE_AMD64) != target_machine:
            continue
        urls = msdl_candidate_urls(fi)
        if urls:
            items.append((sha, urls[0], fi.get("version", "")))
    with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as ex:
        results = list(ex.map(lambda it: grab(args.cache, it), items))

    exact = [r for r in results if r[2] == "EXACT"]
    collide = [r for r in results if r[2] == "COLLIDE"]
    errors = [r for r in results if r[2] not in ("EXACT", "COLLIDE")]
    new_real = {r[3] for r in results if r[3] and r[4]}
    print(f"total={len(results)} exact={len(exact)} collide={len(collide)} "
          f"errs={len(errors)} newly_saved={len(new_real)}")
    for r in errors:
        print(f"  ERR {r[0][:12]} {r[1]} {r[3]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
