"""Session identity, atomic disk locking, validation fingerprinting, and secret redaction for SVMetal Core.

Used by watch.py and directly unit-tested in CI without requiring a physical GPU or macOS image.
"""
from __future__ import annotations

import ctypes as c
from ctypes import wintypes as wt
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess as sp
from typing import Any, Optional

PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
STILL_ACTIVE = 259
ERROR_ACCESS_DENIED = 5


class _FILETIME(c.Structure):
    _fields_ = [('dwLowDateTime', wt.DWORD), ('dwHighDateTime', wt.DWORD)]


def get_process_creation_filetime(pid: int) -> Optional[int]:
    """Return 64-bit Windows FILETIME creation timestamp for PID, or None if not running / inaccessible."""
    if pid <= 0 or os.name != 'nt':
        return None
    k32 = c.WinDLL('kernel32', use_last_error=True)
    k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    k32.OpenProcess.restype = wt.HANDLE
    k32.GetExitCodeProcess.argtypes = [wt.HANDLE, c.POINTER(wt.DWORD)]
    k32.GetExitCodeProcess.restype = wt.BOOL
    k32.GetProcessTimes.argtypes = [
        wt.HANDLE,
        c.POINTER(_FILETIME),
        c.POINTER(_FILETIME),
        c.POINTER(_FILETIME),
        c.POINTER(_FILETIME),
    ]
    k32.GetProcessTimes.restype = wt.BOOL
    k32.CloseHandle.argtypes = [wt.HANDLE]
    k32.CloseHandle.restype = wt.BOOL

    h = k32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
    if not h:
        return None
    try:
        code = wt.DWORD(0)
        if k32.GetExitCodeProcess(h, c.byref(code)) and code.value != STILL_ACTIVE:
            return None
        ct, et, kt, ut = _FILETIME(), _FILETIME(), _FILETIME(), _FILETIME()
        if not k32.GetProcessTimes(h, c.byref(ct), c.byref(et), c.byref(kt), c.byref(ut)):
            return None
        return (int(ct.dwHighDateTime) << 32) | int(ct.dwLowDateTime)
    finally:
        k32.CloseHandle(h)


def is_process_identity_alive(pid: int, expected_start_filetime: Optional[int] = None) -> bool:
    """Verify PID is alive AND (when expected_start_filetime is given) matches its original creation time."""
    if pid <= 0:
        return False
    if os.name != 'nt':
        try:
            os.kill(pid, 0)
            return True
        except OSError:
            return False

    k32 = c.WinDLL('kernel32', use_last_error=True)
    k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    k32.OpenProcess.restype = wt.HANDLE
    k32.GetExitCodeProcess.argtypes = [wt.HANDLE, c.POINTER(wt.DWORD)]
    k32.GetExitCodeProcess.restype = wt.BOOL
    k32.GetProcessTimes.argtypes = [
        wt.HANDLE,
        c.POINTER(_FILETIME),
        c.POINTER(_FILETIME),
        c.POINTER(_FILETIME),
        c.POINTER(_FILETIME),
    ]
    k32.GetProcessTimes.restype = wt.BOOL
    k32.CloseHandle.argtypes = [wt.HANDLE]
    k32.CloseHandle.restype = wt.BOOL

    h = k32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, int(pid))
    if not h:
        err = c.get_last_error()
        # Access denied means a higher-privilege process owns that PID; only treat alive if we cannot disprove identity.
        return err == ERROR_ACCESS_DENIED and expected_start_filetime is None
    try:
        code = wt.DWORD(0)
        if not k32.GetExitCodeProcess(h, c.byref(code)):
            return False
        if code.value != STILL_ACTIVE:
            return False
        if expected_start_filetime is not None and expected_start_filetime > 0:
            ct, et, kt, ut = _FILETIME(), _FILETIME(), _FILETIME(), _FILETIME()
            if k32.GetProcessTimes(h, c.byref(ct), c.byref(et), c.byref(kt), c.byref(ut)):
                actual_ft = (int(ct.dwHighDateTime) << 32) | int(ct.dwLowDateTime)
                # Exact match (or within 10ms = 100,000 ticks) guards against OS PID reuse!
                return abs(actual_ft - int(expected_start_filetime)) <= 100_000
        return True
    finally:
        k32.CloseHandle(h)


# Match full OSK values including spaces & parentheses (e.g. "isa-applesmc,osk=word1 word2 (c)...") up to comma, quote, flag, or EOL
_OSK_RE = re.compile(r'(osk=)([^,"\r\n]+?)(?=(?:,|"|\s+-[a-z]|$))', re.IGNORECASE)
_BEARER_RE = re.compile(r'(Bearer\s+)[A-Za-z0-9_\-\.=]{8,}', re.IGNORECASE)
_SECRET_KEY_RE = re.compile(r'(?:_TOKEN|_OSK|_SECRET|_KEY|_PASSWORD)$', re.IGNORECASE)


def redact_cmd(cmd: list[str]) -> list[str]:
    """Return a copy of QEMU argv with Apple SMC OSK and Bearer tokens scrubbed before logging to disk."""
    out: list[str] = []
    for item in cmd:
        s = _OSK_RE.sub(r'\1<REDACTED>', str(item))
        s = _BEARER_RE.sub(r'\1<REDACTED>', s)
        out.append(s)
    return out


def redact_env_line(key: str, value: str) -> str:
    """Format an environment variable line for env.txt with secrets redacted."""
    if _SECRET_KEY_RE.search(key) or 'OSK' in key.upper():
        return f'{key}=<REDACTED>'
    scrubbed = _OSK_RE.sub(r'\1<REDACTED>', value)
    return f'{key}={scrubbed}'


def sha256_file(path: Path) -> str:
    """Compute lowercase SHA-256 hex digest of a file, or empty string if missing."""
    try:
        h = hashlib.sha256()
        with path.open('rb') as fh:
            for chunk in iter(lambda: fh.read(65536), b''):
                h.update(chunk)
        return h.hexdigest().lower()
    except OSError:
        return ''


def query_nvidia_driver_version(gpu_uuid: str = '') -> str:
    """Query installed NVIDIA driver version via nvidia-smi (returns empty string if unavailable)."""
    smi = Path(os.environ.get('SystemRoot', r'C:\Windows')) / 'System32' / 'nvidia-smi.exe'
    exe = str(smi) if smi.is_file() else 'nvidia-smi.exe'
    args = [exe, '--query-gpu=driver_version', '--format=csv,noheader']
    if gpu_uuid:
        args.extend(['-i', gpu_uuid])
    try:
        r = sp.run(args, capture_output=True, text=True, timeout=4)
        if r.returncode == 0 and r.stdout.strip():
            return r.stdout.strip().splitlines()[0].strip()
    except Exception:
        pass
    return ''


def compute_validation_fingerprint(
    gpu_uuid: str,
    driver_version: str,
    profile_path: Path,
    reims_dll_path: Optional[Path] = None,
    manifest_path: Optional[Path] = None,
    core_version: str = 'v0.8.2',
) -> dict[str, Any]:
    """Build deterministic fingerprint binding Check/Firmware pass markers to current GPU, driver, DLL, and config."""
    return {
        'schema': 2,
        'core_version': core_version,
        'gpu_uuid': (gpu_uuid or '').strip(),
        'driver_version': (driver_version or '').strip(),
        'profile_sha256': sha256_file(profile_path) if profile_path else '',
        'reims_dll_sha256': sha256_file(reims_dll_path) if reims_dll_path else '',
        'manifest_sha256': sha256_file(manifest_path) if manifest_path else '',
    }


def write_validation_marker(marker_path: Path, run_dir: Path, fingerprint: dict[str, Any]) -> None:
    payload = dict(fingerprint)
    payload['run'] = str(run_dir)
    payload['recorded_utc'] = datetime.now(timezone.utc).isoformat()
    tmp = marker_path.with_suffix(marker_path.suffix + '.tmp')
    tmp.write_text(json.dumps(payload, indent=2), encoding='utf-8')
    os.replace(tmp, marker_path)


def validate_marker_file(marker_path: Path, expected_fp: dict[str, Any]) -> tuple[bool, str]:
    """Validate a passed-Check.txt / passed-A-*.txt marker against current fingerprint.

    Rejects missing markers, legacy unversioned plain-text markers, or any mismatch in
    gpu_uuid / driver_version / profile_sha256 / reims_dll_sha256 / core_version.
    """
    if not marker_path.is_file():
        return False, f'missing marker {marker_path.name}'
    try:
        raw = marker_path.read_text(encoding='utf-8-sig').strip()
        data = json.loads(raw)
        if not isinstance(data, dict) or data.get('schema') != 2:
            return False, f'stale legacy marker format in {marker_path.name}'
    except Exception:
        return False, f'unparseable or legacy marker {marker_path.name}'

    for key in ('core_version', 'gpu_uuid', 'driver_version', 'profile_sha256', 'reims_dll_sha256', 'manifest_sha256'):
        exp_val = str(expected_fp.get(key, '') or '')
        got_val = str(data.get(key, '') or '')
        if exp_val != got_val:
            return False, f'{marker_path.name} invalidated: {key} changed ({got_val[:16]!r} -> {exp_val[:16]!r})'
    return True, 'ok'


def acquire_disk_lock(
    lock_path: Path,
    owner_pid: int,
    session_id: str,
    run_dir: Path,
    core_version: str = 'v0.8.2',
    owner_start_filetime: Optional[int] = None,
    identity_alive_fn=is_process_identity_alive,
) -> dict[str, Any]:
    """Atomically acquire an exclusive disk lock via O_CREAT | O_EXCL, cleaning verified stale locks only."""
    if not str(lock_path).lower().endswith('.lock'):
        raise ValueError(f'Refusing to use non-.lock path as disk lock: {lock_path}')
    start_ft = owner_start_filetime if owner_start_filetime is not None else get_process_creation_filetime(owner_pid)
    payload = {
        'schema': 2,
        'pid': int(owner_pid),
        'start_filetime': start_ft,
        'watcher_pid': int(owner_pid),
        'watcher_start_filetime': start_ft,
        'session_id': session_id,
        'core': core_version,
        'run': str(run_dir),
        'started_utc': datetime.now(timezone.utc).isoformat(),
    }

    for _attempt in range(2):
        try:
            fd = os.open(str(lock_path), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            try:
                os.write(fd, json.dumps(payload, indent=2).encode('utf-8'))
                os.fsync(fd)
            finally:
                os.close(fd)
            return payload
        except FileExistsError:
            # Never read or unlink an unexpectedly oversized file (> 64 KiB)
            try:
                st = lock_path.stat()
                if st.st_size > 65536:
                    raise RuntimeError(
                        f'Refusing to remove oversized file as disk lock ({st.st_size} bytes): {lock_path}'
                    )
            except OSError:
                pass
            # Inspect existing lock to verify whether the recorded owner is still alive with the same start time
            existing: dict[str, Any] = {}
            try:
                existing = json.loads(lock_path.read_text(encoding='utf-8-sig'))
            except Exception:
                existing = {}
            old_pid = int(existing.get('pid', 0) or 0)
            old_ft = existing.get('start_filetime')
            old_wpid = int(existing.get('watcher_pid', 0) or 0)
            old_wft = existing.get('watcher_start_filetime')

            owner_alive = False
            if old_pid > 0 and identity_alive_fn(old_pid, old_ft):
                owner_alive = True
            elif old_wpid > 0 and identity_alive_fn(old_wpid, old_wft):
                owner_alive = True

            if owner_alive:
                raise RuntimeError(
                    f'Disk lock active ({lock_path.name}): held by live session '
                    f'{existing.get("session_id", "unknown")} (PID={old_pid}, watcher={old_wpid})'
                )
            # Stale lock from a dead process — remove and retry atomic O_EXCL create once
            try:
                lock_path.unlink(missing_ok=True)
            except OSError as exc:
                raise RuntimeError(f'Failed to clean stale disk lock {lock_path}: {exc}') from exc

    raise RuntimeError(f'Concurrent disk lock contention on {lock_path}')


def update_disk_lock_qemu(lock_path: Path, lock_payload: dict[str, Any], qemu_pid: int) -> None:
    """Update owned disk lock atomically with spawned QEMU PID and kernel creation FILETIME."""
    updated = dict(lock_payload)
    updated['pid'] = int(qemu_pid)
    updated['start_filetime'] = get_process_creation_filetime(qemu_pid)
    tmp = lock_path.with_suffix(lock_path.suffix + '.tmp')
    tmp.write_text(json.dumps(updated, indent=2), encoding='utf-8')
    os.replace(tmp, lock_path)


def write_active_session(
    session_path: Path,
    *,
    session_id: str,
    mode: str,
    core_id: str,
    qemu_pid: int,
    watcher_pid: int,
    qmp_port: int,
    disk_path: Path,
    run_dir: Path,
    qemu_start_filetime: Optional[int] = None,
    watcher_start_filetime: Optional[int] = None,
) -> dict[str, Any]:
    """Atomically write core/work/active-session.json so Manager/CLI uniquely identifies SVMetal's QEMU."""
    data = {
        'schema': 1,
        'session_id': session_id,
        'core_id': core_id,
        'mode': mode,
        'qemu_pid': int(qemu_pid),
        'qemu_start_filetime': qemu_start_filetime if qemu_start_filetime is not None else get_process_creation_filetime(qemu_pid),
        'watcher_pid': int(watcher_pid),
        'watcher_start_filetime': watcher_start_filetime if watcher_start_filetime is not None else get_process_creation_filetime(watcher_pid),
        'qmp_port': int(qmp_port),
        'disk_path': str(disk_path),
        'run_dir': str(run_dir),
        'started_utc': datetime.now(timezone.utc).isoformat(),
    }
    tmp = session_path.with_suffix('.json.tmp')
    tmp.write_text(json.dumps(data, indent=2), encoding='utf-8')
    os.replace(tmp, session_path)
    return data
