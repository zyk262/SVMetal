#!/usr/bin/env python3
"""
SVMetal v0.7.8 — Pure-Python ECMA-119 (ISO 9660 + Joliet) Read-Only Verifier.
Parses Primary Volume Descriptor (sector 16), Joliet Supplementary Volume Descriptor,
walks the full directory tree, extracts every file, verifies SHA256SUMS.txt, and
asserts all macOS scripts (.sh/.pl/.swift) use pure LF line endings.
"""

from __future__ import annotations

import hashlib
import struct
import sys
from pathlib import Path

SECTOR = 2048


def read_sector(buf: bytes, lba: int) -> bytes:
    return buf[lba * SECTOR : (lba + 1) * SECTOR]


def parse_dir(buf: bytes, root_lba: int, root_size: int, joliet: bool, prefix: str = "") -> dict[str, bytes]:
    files: dict[str, bytes] = {}
    data = buf[root_lba * SECTOR : root_lba * SECTOR + root_size]
    pos = 0
    while pos < len(data):
        rec_len = data[pos]
        if rec_len == 0:
            # Advance to next 2048-byte sector boundary
            next_sec = ((pos // SECTOR) + 1) * SECTOR
            if next_sec >= len(data):
                break
            pos = next_sec
            continue
        rec = data[pos : pos + rec_len]
        pos += rec_len
        ext_lba = struct.unpack_from("<I", rec, 2)[0]
        ext_len = struct.unpack_from("<I", rec, 10)[0]
        flags = rec[25]
        name_len = rec[32]
        raw_name = rec[33 : 33 + name_len]
        # Skip '.' (0x00) and '..' (0x01)
        if raw_name in (b"\x00", b"\x01"):
            continue
        if joliet:
            name = raw_name.decode("utf-16-be")
        else:
            name = raw_name.decode("ascii", errors="replace")
        if ";" in name:
            name = name.split(";", 1)[0]
        if name.endswith("."):
            name = name[:-1]
        full = f"{prefix}/{name}" if prefix else name
        if flags & 0x02:
            files.update(parse_dir(buf, ext_lba, ext_len, joliet, full))
        else:
            files[full] = buf[ext_lba * SECTOR : ext_lba * SECTOR + ext_len]
    return files


def verify_iso(iso_path: Path) -> int:
    buf = iso_path.read_bytes()
    assert len(buf) >= 18 * SECTOR and len(buf) % SECTOR == 0, f"Invalid ISO size: {len(buf)}"

    pvd = read_sector(buf, 16)
    assert pvd[0] == 1 and pvd[1:6] == b"CD001", "Missing ISO 9660 Primary Volume Descriptor (CD001)"
    vol_id = pvd[40:72].decode("ascii", errors="replace").strip()

    joliet_root = None
    for sec in range(17, 32):
        d = read_sector(buf, sec)
        if d[1:6] != b"CD001":
            break
        if d[0] == 255:
            break
        if d[0] == 2:
            esc = d[88:91]
            if esc in (b"%/@", b"%/C", b"%/E"):
                root_rec = d[156 : 156 + 34]
                joliet_root = (
                    struct.unpack_from("<I", root_rec, 2)[0],
                    struct.unpack_from("<I", root_rec, 10)[0],
                )
                break
    assert joliet_root is not None, "Missing Joliet Supplementary Volume Descriptor (required for long filenames)"

    files = parse_dir(buf, joliet_root[0], joliet_root[1], joliet=True)
    assert "SHA256SUMS.txt" in files, f"Missing SHA256SUMS.txt in ISO (found: {sorted(files)})"
    sums_text = files["SHA256SUMS.txt"].decode("utf-8")

    checked = 0
    for line in sums_text.splitlines():
        line = line.strip()
        if not line:
            continue
        exp_sha, rel = line.split("  ", 1)
        assert rel in files, f"Expected file missing from ISO: {rel}"
        content = files[rel]
        act_sha = hashlib.sha256(content).hexdigest()
        assert act_sha == exp_sha, f"SHA mismatch for {rel}: {act_sha} != {exp_sha}"
        if rel.endswith((".sh", ".pl", ".swift")):
            assert b"\r" not in content, f"CRLF detected in macOS script inside ISO: {rel}"
        checked += 1

    iso_sha = hashlib.sha256(buf).hexdigest()
    print(f"ISO_VERIFY_ECMA119 PASS: volume={vol_id} size={len(buf)} bytes joliet=True files_verified={checked} iso_sha256={iso_sha}")
    for name in sorted(files):
        print(f"  - {name} ({len(files[name])} bytes)")
    return 0


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: verify_iso.py <path-to-iso>")
    raise SystemExit(verify_iso(Path(sys.argv[1])))
