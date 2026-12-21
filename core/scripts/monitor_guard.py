"""Monotonic heartbeat tracker & fault classifier for SVMetal Core v0.8.2.

Separates:
  - HARDWARE_STOP        (STOP.txt latched by Watch-NVIDIA.ps1 -> EMERGENCY_HALT)
  - WINDOWS_EVENT_ALERT  (run/ALERT written by events.ps1      -> EMERGENCY_HALT)
  - GPU_RUNTIME_FAULT    (DEVICE_LOST / ICD / WSI fatal        -> EMERGENCY_HALT)
  - MONITOR_EXITED       (Watch-NVIDIA.ps1 PID died            -> GRACEFUL_ACPI)
  - HEARTBEAT_STALE      (guard.alive unchanged >15s monotonic -> GRACEFUL_ACPI)
  - OBSERVER_EXITED      (events.ps1 exited unexpectedly       -> GRACEFUL_ACPI)

All timeouts use time.monotonic() (never wall-clock time.time()), making the tracker
immune to NTP / manual / wake system-clock adjustments.
"""
from __future__ import annotations

import ctypes as c
from ctypes import wintypes as wt
from dataclasses import dataclass
from pathlib import Path
import time
from typing import Callable, Optional


PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
STILL_ACTIVE = 259
ERROR_ACCESS_DENIED = 5
ERROR_INVALID_PARAMETER = 87

DEFAULT_HEARTBEAT_TIMEOUT_SEC = 15.0
DEFAULT_DELAY_WARN_SEC = 5.0
DEFAULT_ACPI_GRACE_SEC = 25.0


def is_windows_pid_alive(pid: int) -> bool:
    """Return True if Windows PID is currently alive (works across Medium -> Admin integrity)."""
    if pid <= 0:
        return False
    k32 = c.WinDLL('kernel32', use_last_error=True)
    k32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    k32.OpenProcess.restype = wt.HANDLE
    k32.GetExitCodeProcess.argtypes = [wt.HANDLE, c.POINTER(wt.DWORD)]
    k32.GetExitCodeProcess.restype = wt.BOOL
    k32.CloseHandle.argtypes = [wt.HANDLE]
    k32.CloseHandle.restype = wt.BOOL

    h = k32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not h:
        err = c.get_last_error()
        # Access denied means the process exists at a higher privilege/protected level.
        if err == ERROR_ACCESS_DENIED:
            return True
        return False
    try:
        code = wt.DWORD(0)
        if not k32.GetExitCodeProcess(h, c.byref(code)):
            return True
        return code.value == STILL_ACTIVE
    finally:
        k32.CloseHandle(h)


def parse_guard_pid(guard_file: Path) -> Optional[int]:
    """Read line 1 of guard.alive as integer PID (backward-compatible with Watch-NVIDIA.ps1)."""
    try:
        text = guard_file.read_text(encoding='ascii', errors='ignore').strip()
        if not text:
            return None
        first_line = text.splitlines()[0].strip()
        pid = int(first_line)
        return pid if pid > 0 else None
    except Exception:
        return None


@dataclass(frozen=True)
class GuardEvaluation:
    """Result of one watch loop safety check."""
    ok: bool
    category: str           # OK | HARDWARE_STOP | WINDOWS_EVENT_ALERT | MONITOR_EXITED | HEARTBEAT_STALE | OBSERVER_EXITED
    action: str             # CONTINUE | EMERGENCY_HALT | GRACEFUL_ACPI
    reason: str
    write_stop_file: bool   # False if STOP.txt already written by Watch-NVIDIA.ps1
    heartbeat_age_mono: float
    monitor_pid: Optional[int]
    monitor_pid_alive: Optional[bool]
    delay_warning: Optional[str] = None


class MonotonicGuardTracker:
    """Tracks Watch-NVIDIA.ps1 heartbeat via monotonic clock + live PID verification."""

    def __init__(
        self,
        stop_file: Path,
        guard_file: Path,
        alert_file: Path,
        heartbeat_timeout_sec: float = DEFAULT_HEARTBEAT_TIMEOUT_SEC,
        delay_warn_sec: float = DEFAULT_DELAY_WARN_SEC,
        clock_fn: Callable[[], float] = time.monotonic,
        pid_alive_fn: Callable[[int], bool] = is_windows_pid_alive,
    ):
        self.stop_file = Path(stop_file)
        self.guard_file = Path(guard_file)
        self.alert_file = Path(alert_file)
        self.heartbeat_timeout_sec = float(heartbeat_timeout_sec)
        self.delay_warn_sec = float(delay_warn_sec)
        self._clock = clock_fn
        self._pid_alive = pid_alive_fn

        self._last_mtime_ns: Optional[int] = None
        self._last_text: Optional[str] = None
        self._last_pid: Optional[int] = None
        self._last_seen_mono: float = self._clock()
        self._warned_for_current_stall: bool = False
        self.max_observed_delay_sec: float = 0.0
        self.delay_warn_count: int = 0
        self.resync_initial()

    def resync_initial(self) -> None:
        """Seed baseline mtime/PID at tracker start using monotonic clock."""
        now = self._clock()
        self._last_seen_mono = now
        if self.guard_file.is_file():
            try:
                st = self.guard_file.stat()
                self._last_mtime_ns = st.st_mtime_ns
                txt = self.guard_file.read_text(encoding='ascii', errors='ignore').strip()
                self._last_text = txt
                self._last_pid = parse_guard_pid(self.guard_file)
            except OSError:
                pass

    def _read_guard_state(self, now_mono: float) -> tuple[bool, Optional[int], Optional[bool], float]:
        exists = self.guard_file.is_file()
        if exists:
            try:
                st = self.guard_file.stat()
                txt = self.guard_file.read_text(encoding='ascii', errors='ignore').strip()
                pid = parse_guard_pid(self.guard_file)
                if pid is not None:
                    self._last_pid = pid
                changed = (
                    self._last_mtime_ns is None
                    or st.st_mtime_ns != self._last_mtime_ns
                    or (txt and txt != self._last_text)
                )
                if changed:
                    self._last_mtime_ns = st.st_mtime_ns
                    if txt:
                        self._last_text = txt
                    self._last_seen_mono = now_mono
                    self._warned_for_current_stall = False
            except OSError:
                pass

        age = max(0.0, now_mono - self._last_seen_mono)
        if age > self.max_observed_delay_sec:
            self.max_observed_delay_sec = age
        pid_alive = self._pid_alive(self._last_pid) if self._last_pid is not None else None
        return exists, self._last_pid, pid_alive, age

    NON_HARDWARE_STOP_TAGS = ('[MONITOR_EXITED]', '[HEARTBEAT_STALE]', '[OBSERVER_EXITED]')


    def check_emergency_only(self) -> Optional[GuardEvaluation]:
        """Fast check used during graceful ACPI grace window: only hardware/event emergencies interrupt ACPI."""
        now = self._clock()
        age = max(0.0, now - self._last_seen_mono)
        if self.stop_file.is_file():
            existing = ''
            try:
                existing = self.stop_file.read_text(encoding='utf-8', errors='replace').strip().replace('\r\n', ' | ').replace('\n', ' | ')
            except OSError:
                pass
            if not any(tag in existing for tag in self.NON_HARDWARE_STOP_TAGS):
                return GuardEvaluation(
                    ok=False,
                    category='HARDWARE_STOP',
                    action='EMERGENCY_HALT',
                    reason=f'Monitor latched STOP.txt: {existing[:200]}',
                    write_stop_file=False,
                    heartbeat_age_mono=age,
                    monitor_pid=self._last_pid,
                    monitor_pid_alive=None,
                )
        if self.alert_file.is_file():
            alert_txt = ''
            try:
                alert_txt = self.alert_file.read_text(encoding='utf-8', errors='replace').strip()
            except OSError:
                pass
            return GuardEvaluation(
                ok=False,
                category='WINDOWS_EVENT_ALERT',
                action='EMERGENCY_HALT',
                reason=f'Windows fault event ALERT: {alert_txt or "Host event or dump"}',
                write_stop_file=True,
                heartbeat_age_mono=age,
                monitor_pid=self._last_pid,
                monitor_pid_alive=None,
            )
        return None

    def evaluate(self, observer_returncode: Optional[int] = None) -> GuardEvaluation:
        """Evaluate all safety conditions with strict priority: hardware emergency > monitor exit > heartbeat stale > observer exit."""
        # 1. Real hardware / Windows event emergency ALWAYS wins immediately!
        emerg = self.check_emergency_only()
        if emerg is not None:
            return emerg

        now = self._clock()
        exists, pid, pid_alive, age = self._read_guard_state(now)

        # 2. Monitor process died unexpectedly (without latching STOP.txt)
        if not exists and (pid_alive is not True or age > self.heartbeat_timeout_sec):
            return GuardEvaluation(
                ok=False,
                category='MONITOR_EXITED',
                action='GRACEFUL_ACPI',
                reason=f'Monitor guard.alive missing (last PID={pid})',
                write_stop_file=True,
                heartbeat_age_mono=age,
                monitor_pid=pid,
                monitor_pid_alive=pid_alive,
            )

        if pid_alive is False:
            return GuardEvaluation(
                ok=False,
                category='MONITOR_EXITED',
                action='GRACEFUL_ACPI',
                reason=f'Independent monitor process exited (PID={pid}, age={age:.1f}s)',
                write_stop_file=True,
                heartbeat_age_mono=age,
                monitor_pid=pid,
                monitor_pid_alive=False,
            )

        # 3. Monitor PID alive, but heartbeat exceeded monotonic tolerance (> 15.0s)
        if age > self.heartbeat_timeout_sec:
            return GuardEvaluation(
                ok=False,
                category='HEARTBEAT_STALE',
                action='GRACEFUL_ACPI',
                reason=f'Monitor heartbeat delayed {age:.1f}s > {self.heartbeat_timeout_sec:.1f}s (PID={pid}, alive={pid_alive})',
                write_stop_file=True,
                heartbeat_age_mono=age,
                monitor_pid=pid,
                monitor_pid_alive=pid_alive,
            )

        # 4. Observer script (events.ps1) exited prematurely without ALERT
        if observer_returncode is not None:
            return GuardEvaluation(
                ok=False,
                category='OBSERVER_EXITED',
                action='GRACEFUL_ACPI',
                reason=f'Windows event observer (events.ps1) exited unexpectedly (rc={observer_returncode})',
                write_stop_file=True,
                heartbeat_age_mono=age,
                monitor_pid=pid,
                monitor_pid_alive=pid_alive,
            )

        # 5. Healthy (optionally emit one warning per stall when delay exceeds 5s but < 15s)
        warn = None
        if age >= self.delay_warn_sec and not self._warned_for_current_stall:
            self._warned_for_current_stall = True
            self.delay_warn_count += 1
            warn = (
                f'SV082 guard heartbeat delayed {age:.1f}s (PID={pid} alive, '
                f'within {self.heartbeat_timeout_sec:.0f}s monotonic tolerance)'
            )

        return GuardEvaluation(
            ok=True,
            category='OK',
            action='CONTINUE',
            reason='ok',
            write_stop_file=False,
            heartbeat_age_mono=age,
            monitor_pid=pid,
            monitor_pid_alive=pid_alive,
            delay_warning=warn,
        )
