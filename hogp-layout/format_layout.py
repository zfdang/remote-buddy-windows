#!/usr/bin/env python3
# Copyright (C) 2026 Remote Buddy Contributors
# SPDX-License-Identifier: GPL-3.0-only
"""Reformat HidOverGattLayouts.cs into release -> patch groups with change markers.

Reads the runtime entries directly from the C# file (so no duplicate source file is
needed), attaches Winbindex release/KB metadata and `? … INFERRED` unverified candidate
comments from data/, and writes the formatted file back. Runtime lookup data is unchanged.

Usage:
    python3 hogp-layout/format_layout.py [--check]
        --check   verify the current file is already formatted without modifying it
"""

from __future__ import annotations

import argparse
import gzip
import json
import re
from collections import defaultdict
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parent
LAYOUT = REPO / "src/RemoteBuddy.Platform.Windows/Input/HidOverGattLayouts.cs"
INFERRED = HERE / "data/inferred.json"
WINBINDEX = HERE / "data/winbindex-hogp.json.gz"
LINE = re.compile(
    r'^\s*\["([0-9a-fA-F]{64})"\]\s*=\s*new\(0x([0-9A-Fa-f]+),\s*(\d+),\s*("[^"]*"|null)\),?\s*(?://.*)?$',
    re.MULTILINE,
)

RELEASES = [
    ("Windows 10 1703", "15063"),
    ("Windows 10 1709", "16299"),
    ("Windows 10 1803", "17134"),
    ("Windows 10 1809 / LTSC 2019", "17763"),
    ("Windows 10 1903 / 1909", "18362"),
    ("Windows 10 2004 / 20H2 / 21H1 / 21H2 / 22H2", "19041"),
    ("Windows 11 21H2", "22000"),
    ("Windows 11 Insider (22H2 beta)", "22406"),
    ("Windows 11 22H2 / 23H2", "22621"),
    ("Windows 11 24H2 / 25H2", "26100"),
    ("Windows 11 26H1", "28000"),
    ("Windows 11 Insider (Canary)", "29591+"),
]
RELEASE_BY_BRANCH = {b: name for name, b in RELEASES}
EXTRA_26H1 = "404a1b1181c64c02b9b5ca69bbeb09a48d247378c5a249b6c72985273fca0f9e"
winbindex = json.load(gzip.open(WINBINDEX, "rb")) if WINBINDEX.exists() else {}


def meta(sha):
    e = winbindex.get(sha)
    if not e:
        return ""
    parts = []
    wins = sorted({w for w in e.get("windowsVersions", {}) if w and w != "BASE"})
    if wins:
        parts.append(", ".join(wins))
    kbs = sorted({kb for w in e.get("windowsVersions", {}).values() for kb in w if kb != "BASE"})
    if kbs:
        parts.append("/".join(kbs[:2]))
    return " · ".join(parts)


def branch_of(ver):
    m = re.match(r"10\.0\.(\d+)\.", ver or "")
    return m.group(1) if m else None


def version_key(ver):
    m = re.match(r"10\.0\.(\d+)\.(\d+)", ver or "")
    return tuple(int(x) for x in m.groups()) if m else (0, 0)


def group_key(sha, ver):
    if sha == EXTRA_26H1 or branch_of(ver) == "28000":
        return "28000"
    b = branch_of(ver)
    if b is None:
        return None
    if b in RELEASE_BY_BRANCH:
        return b
    if b.startswith(("295", "296", "297")):
        return "29591+"
    return b


def build(text: str) -> tuple[str, int]:
    rows = [(sha.lower(), int(rva, 16), int(off), None if ver == "null" else ver.strip('"'))
            for sha, rva, off, ver in LINE.findall(text)]
    assert rows, "no layout entries found"

    groups = defaultdict(list)
    for r in rows:
        groups[group_key(r[0], r[3])].append(("known", r, None))
    if INFERRED.exists():
        for item in json.loads(INFERRED.read_text(encoding="utf-8")):
            b = str(item["branch"])
            if b in RELEASE_BY_BRANCH:
                groups[b].append(("inferred", None, item))

    head = text[: text.index("    private static readonly Dictionary")].rstrip("\n")
    tail = text[text.index("    public static int Count"):]
    out = [head]
    if "/// <summary>" not in head:
        out.append("    /// <summary>")
        out.append("    /// Grouped by Windows release / build branch, then sorted by patch version.")
        out.append("    /// Within a group, 'layout change' marks the first patch where RVA or MAC offset")
        out.append("    /// differs from the previous patch; '?' lines are unverified positional guesses")
        out.append("    /// for Winbindex versions not yet resolved, and are not part of the lookup table.")
        out.append("    /// Runtime lookup stays O(1) by exact SHA-256.")
        out.append("    /// </summary>")
        out.append("")
    out.append("    private static readonly Dictionary<string, HidOverGattLayout> KnownLayouts =")
    out.append("        new(StringComparer.OrdinalIgnoreCase)")
    out.append("        {")

    keys = [b for _, b in RELEASES] + [k for k in groups if k not in [b for _, b in RELEASES]]
    for b in keys:
        if b not in groups:
            continue
        entries = sorted(
            groups[b],
            key=lambda x: (
                version_key(x[1][3] if x[0] == "known" else x[2]["version"]),
                x[0] != "known",
                x[1][0] if x[0] == "known" else x[2]["sha256"],
            ),
        )
        known_entries = [x[1] for x in entries if x[0] == "known"]
        title = RELEASE_BY_BRANCH.get(b, "Unversioned / unknown build branch")
        rva_seq, off_seq = [], []
        for _, rva, off, _ in known_entries:
            if not rva_seq or rva_seq[-1] != rva:
                rva_seq.append(rva)
            if not off_seq or off_seq[-1] != off:
                off_seq.append(off)
        header = f"            // ── {title}" + (f" · 10.0.{b} " if b else " ")
        out.append("")
        out.append(header + "─" * max(4, 100 - len(header)))
        out.append(
            f"            //     {len(known_entries)} verified patches · RVA chain: {' → '.join(f'0x{x:X}' for x in rva_seq)}"
            f" · MAC offset: {' → '.join(map(str, off_seq))}"
        )
        prev = None
        for kind, row, item in entries:
            if kind == "inferred":
                guess_txt = "?"
                if item["guess"]:
                    rva_s, off_s = item["guess"].split(",")
                    guess_txt = f"0x{int(rva_s, 16):X}, {off_s}"
                kbs = "/".join(item["kbs"][:2])
                kb_txt = f" · {kbs}" if kbs else ""
                out.append(
                    f"            //     ? {item['version']} · {item['sha256'][:12]}…"
                    f" · INFERRED {guess_txt} ({item['confidence']} between"
                    f" {item['before']}..{item['after']}) · unverified, not in lookup table{kb_txt}"
                )
                continue
            sha, rva, off, ver = row
            ver_str = f'"{ver}"' if ver else "null"
            parts = []
            if prev is not None and (rva, off) != prev:
                changes = []
                if rva != prev[0]:
                    changes.append(f"RVA 0x{prev[0]:X} → 0x{rva:X}")
                if off != prev[1]:
                    changes.append(f"MAC offset {prev[1]} → {off}")
                parts.append("◀ layout change: " + ", ".join(changes))
            info = meta(sha)
            if info:
                parts.append(info)
            comment = f" // {'; '.join(parts)}" if parts else ""
            out.append(f'            ["{sha}"] = new(0x{rva:X}, {off}, {ver_str}),{comment}')
            prev = (rva, off)

    out.append("        };")
    out.append("")
    out.append(tail)
    return "\n".join(out).rstrip() + "\n", len(rows)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="verify formatting without writing")
    args = parser.parse_args()
    text = LAYOUT.read_text(encoding="utf-8")
    formatted, count = build(text)
    if args.check:
        print(f"check: {'OK' if formatted == text else 'DIFF'} ({count} entries)")
        return 0 if formatted == text else 1
    LAYOUT.write_text(formatted, encoding="utf-8")
    print(f"wrote {count} entries in grouped format")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
