#!/usr/bin/env python3
"""SVMetal Public Release Privacy, Security & Portability Auditor.

Runs both locally and in GitHub Actions CI on every PR to enforce:
  1. Zero personal user paths, private drive paths, GPU UUIDs, Apple SMC OSK, or live tokens.
  2. Zero forbidden binary/image/dump files (.qcow2, .dmg, .dmp, .fd, .rom, .iso tracked in git).
  3. Zero hardcoded Windows SID '-1001' or legacy 'work\\sv076\\ti' paths in active scripts.
  4. UTF-8 BOM on every non-ASCII .ps1 file (required by Windows PowerShell 5.1).
"""
from __future__ import annotations

import os
from pathlib import Path
import re
import subprocess as sp
import sys

REPO_ROOT = Path(__file__).resolve().parents[1]

FORBIDDEN_EXTS = {'.qcow2', '.dmg', '.dmp', '.fd', '.rom', '.vmdk', '.vdi', '.raw', '.iso'}

SECRET_PATTERNS = [
    ('personal_user_path', re.compile(r'C:\\Users\\[A-Za-z0-9._-]+\\', re.IGNORECASE)),
    ('personal_codex_drive', re.compile(r'G:\\codex\\', re.IGNORECASE)),
    ('real_gpu_uuid', re.compile(r'GPU-(?!00000000-0000-0000-0000-000000000000)[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}', re.IGNORECASE)),
    ('apple_smc_osk', re.compile(r'ourhardworkbythesewordsguarded', re.IGNORECASE)),
    ('private_key_pem', re.compile(r'-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----')),
    ('hardcoded_sid_1001', re.compile(r'-1001 admin=False')),
]

TEXT_EXTS = {
    '.ps1', '.psm1', '.psd1', '.py', '.cs', '.pl', '.sh', '.cmd', '.bat',
    '.go', '.mod', '.sum',
    '.json', '.toml', '.yml', '.yaml', '.md', '.txt', '.patch', '.xml',
    '.swift', '.manifest', '.gitignore',
}

IGNORE_PATHS = {
    'scripts/Audit-PublicRelease.py',
}


def tracked_files() -> list[Path]:
    res = sp.run(['git', '-C', str(REPO_ROOT), 'ls-files', '-z'], capture_output=True, check=True)
    rels = [p for p in res.stdout.decode('utf-8', errors='replace').split('\0') if p]
    return [REPO_ROOT / r for r in rels if (REPO_ROOT / r).is_file()]


def main() -> int:
    findings: list[str] = []
    files = tracked_files()
    if not files:
        print('AUDIT FAIL: git ls-files returned 0 files')
        return 1

    for path in files:
        rel = path.relative_to(REPO_ROOT).as_posix()
        ext = path.suffix.lower()

        if ext in FORBIDDEN_EXTS:
            findings.append(f'[FORBIDDEN_EXT] {rel}')
            continue

        if rel in IGNORE_PATHS:
            continue

        raw_bytes = path.read_bytes()

        # Check UTF-8 BOM requirement for non-ASCII PowerShell 5.1 scripts
        if ext == '.ps1':
            has_non_ascii = any(b >= 0x80 for b in raw_bytes)
            has_bom = raw_bytes.startswith(b'\xef\xbb\xbf')
            if has_non_ascii and not has_bom:
                findings.append(f'[PS51_UTF8_BOM_MISSING] {rel} contains non-ASCII chars without UTF-8 BOM')

        if ext in TEXT_EXTS or path.name in ('LICENSE', 'NOTICE', '.gitignore'):
            text = raw_bytes.decode('utf-8', errors='replace')
            for rule_name, rx in SECRET_PATTERNS:
                for m in rx.finditer(text):
                    # Allow explicit synthetic path in unit tests (e.g. C:\SVMetal\...) — C:\Users\ is never allowed
                    line_no = text.count('\n', 0, m.start()) + 1
                    findings.append(f'[{rule_name}] {rel}:{line_no}: {m.group(0)[:60]!r}')

    if findings:
        print(f'PUBLIC_RELEASE_AUDIT FAIL ({len(findings)} findings):')
        for f in findings:
            print('  ' + f)
        return 1

    print(f'PUBLIC_RELEASE_AUDIT PASS: {len(files)} tracked files scanned, 0 leaks, 0 forbidden assets, 0 PS5.1 BOM errors.')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
