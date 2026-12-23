#!/usr/bin/env python3
"""Regression test for watch.py guest_display_bad_re under stderr line interleaving."""
from __future__ import annotations

import re
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
WATCH_PY = REPO_ROOT / "core" / "scripts" / "watch.py"


def build_regex(guest_mode: str, expected_scale120: int, expected_mhz: int) -> re.Pattern[str]:
    text = WATCH_PY.read_text(encoding="utf-8")
    assert r"GET_DISPLAYS display=(?!0(?:\s|$))\d+(?=\s|$)" in text, (
        "watch.py is missing hardened guest_display_bad_re boundary matching"
    )
    return re.compile(
        rf"GET_DISPLAYS display=(?!0(?:\s|$))\d+(?=\s|$)"
        rf"|GET_DISPLAYS [^\r\n]*preferred=(?!{re.escape(guest_mode)}(?:\s|$))\d+x\d+(?=\s|$)"
        rf"|GET_DISPLAYS [^\r\n]*scale120=(?!{expected_scale120}(?:\s|$))\d+(?=\s|$)"
        rf"|GET_DISPLAYS [^\r\n]*mhz=(?!{expected_mhz}(?:\s|$))\d+(?=\s|$)"
        rf"|SET_SCANOUT [^\r\n]*accepted=(?!{re.escape(guest_mode)}(?:\s|$))\d+x\d+(?=\s|$)"
        rf"|SV073 REJECT (?:scanout|present)="
        rf"|present_input=(?!{re.escape(guest_mode)}(?:\s|$))\d+x\d+(?=\s|$)"
    )


def main() -> int:
    rx = build_regex("2560x1600", 240, 120000)

    # Interleaved C/Rust stderr lines MUST NOT false-positive
    safe_lines = [
        "SV073 GET_DISPLAYS display=0 modes=1 preferred=2560x1600 scale120=240 mhz=120000",
        "SV073 GET_DISPLAYS display=0 modes=1 preferred=2560x1600 scale120=240 mhz=120000audio_be_set_active_in",
        "SV073 SET_SCANOUT accepted=2560x1600",
        "SV073 SET_SCANOUT accepted=2560x1600dsound_place_out gaps=0",
        "present_input=2560x1600 present_output=2560x1600",
        "present_input=2560x1600audio_open_in",
    ]
    for s in safe_lines:
        assert rx.search(s) is None, f"Unexpected false positive on interleaved/valid line: {s!r}"

    # Genuine display-profile violations MUST still trigger
    bad_lines = [
        "SV073 GET_DISPLAYS display=1 modes=1 preferred=2560x1600 scale120=240 mhz=120000",
        "SV073 GET_DISPLAYS display=0 modes=1 preferred=1920x1080 scale120=240 mhz=120000",
        "SV073 GET_DISPLAYS display=0 modes=1 preferred=2560x1600 scale120=120 mhz=120000",
        "SV073 GET_DISPLAYS display=0 modes=1 preferred=2560x1600 scale120=240 mhz=60000",
        "SV073 SET_SCANOUT accepted=1280x720",
        "SV073 REJECT scanout=1280x720",
        "SV073 REJECT present=1280x720",
        "present_input=1920x1080 frame=1",
    ]
    for s in bad_lines:
        assert rx.search(s) is not None, f"Missed real display-profile violation: {s!r}"

    print(f"TEST_V083_WATCH_DISPLAY_REGEX PASS ({len(safe_lines)} safe + {len(bad_lines)} violation cases)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
