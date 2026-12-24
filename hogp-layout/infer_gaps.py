#!/usr/bin/env python3
# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only
"""Infer candidate layouts for Winbindex versions not yet in the table, by branch position.

Candidates are written to data/inferred.json as unverified hints only; they are never
used as runtime lookup entries. Run format_layout.py afterwards to refresh the `? … INFERRED`
comments inside HidOverGattLayouts.cs.
"""

from __future__ import annotations

import gzip
import json
import re
from collections import defaultdict
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent
LAYOUT = REPO / "src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs"
DATA = HERE / "data"
LINE = re.compile(
    r'^\s*\["([0-9a-fA-F]{64})"\]\s*=\s*new\(0x([0-9A-Fa-f]+),\s*(\d+),\s*("[^"]*"|null)\)',
    re.MULTILINE,
)


def bv(ver):
    m = re.match(r"10\.0\.(\d+)\.(\d+)", ver or "")
    return tuple(int(x) for x in m.groups()) if m else None


def main() -> int:
    text = LAYOUT.read_text(encoding="utf-8")
    known = {m[0].lower(): (int(m[1], 16), int(m[2]), None if m[3] == "null" else m[3].strip('"'))
             for m in LINE.findall(text)}
    index = DATA / "winbindex-hogp.json.gz"
    d = json.load(gzip.open(index, "rb"))

    by_branch = defaultdict(list)
    for h, v in known.items():
        k = bv(v[2])
        if k:
            by_branch[k[0]].append((k, h, "known", v, (k[0], k[1])))
    for h, e in d.items():
        if h in known:
            continue
        ver = (e["fileInfo"].get("version") or "").split(" (")[0]
        k = bv(ver)
        if k:
            by_branch[k[0]].append((k, h, "missing", None, ver))

    out = []
    for b in sorted(by_branch):
        items = sorted(by_branch[b], key=lambda x: (x[0], x[1]))
        knowns = [x for x in items if x[2] == "known"]
        if not knowns:
            continue
        for k, h, status, v, ver in items:
            if status != "missing":
                continue
            before = [x for x in knowns if x[0] < k]
            after = [x for x in knowns if x[0] > k]
            pb = before[-1] if before else None
            pa = after[0] if after else None
            guess = pb[3][:2] if pb else (pa[3][:2] if pa else None)
            label = ("SAME" if pb[3][:2] == pa[3][:2] else "DIFF") if pb and pa else "EDGE"
            out.append({
                "branch": b, "sha256": h, "version": ver,
                "guess": f"0x{guess[0]:X},{guess[1]}" if guess else None,
                "confidence": label,
                "before": f"{pb[4][0]}.{pb[4][1]}" if pb else None,
                "after": f"{pa[4][0]}.{pa[4][1]}" if pa else None,
                "kbs": sorted({kb for w in d[h].get("windowsVersions", {}).values() for kb in w if kb != "BASE"}),
            })
    (DATA / "inferred.json").write_text(json.dumps(out, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"inferred {len(out)} unverified candidates -> {DATA / 'inferred.json'}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
