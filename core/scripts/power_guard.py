"""Windows Modern Standby (S0ix) & S3 compatible host standby prevention for SVMetal Core v0.8.2.

Prevents Windows from automatically entering sleep / Modern Standby while a VM is running,
while explicitly ALLOWING screen-off and lock screen (never sets DisplayRequired).
Uses kernel PowerCreateRequest (PowerRequestSystemRequired + PowerRequestExecutionRequired)
plus SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED), so power behavior is
automatically restored on both normal exit and abnormal process termination.
"""
from __future__ import annotations

import atexit
import ctypes as c
from ctypes import wintypes as wt
import json
import sys


POWER_REQUEST_CONTEXT_VERSION = 0
POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x00000001

# POWER_REQUEST_TYPE enum (winnt.h)
PowerRequestDisplayRequired = 0      # INTENTIONALLY NOT USED (allow screen-off & lock screen)
PowerRequestSystemRequired = 1       # S3 / traditional system sleep prevention
PowerRequestAwayModeRequired = 2
PowerRequestExecutionRequired = 3    # Modern Standby (S0ix) execution preservation

# SetThreadExecutionState flags
ES_SYSTEM_REQUIRED = 0x00000001
ES_CONTINUOUS = 0x80000000
# ES_DISPLAY_REQUIRED (0x00000002) is INTENTIONALLY NOT USED

INVALID_HANDLE_VALUE = c.c_void_p(-1).value


class _REASON_CONTEXT_UNION(c.Union):
    _fields_ = [('SimpleReasonString', wt.LPWSTR)]


class REASON_CONTEXT(c.Structure):
    _fields_ = [
        ('Version', wt.ULONG),
        ('Flags', wt.DWORD),
        ('Reason', _REASON_CONTEXT_UNION),
    ]


class HostPowerGuard:
    """Acquires and cleanly releases Windows host anti-standby power requests."""

    def __init__(self, reason: str = 'SVMetal VM active: preventing automatic host standby (screen-off/lock allowed)'):
        self.reason = reason
        self._handle = None
        self._active_types: list[int] = []
        self._exec_state_active = False
        self._released = False
        self.last_errors: list[str] = []

        self._k32 = c.WinDLL('kernel32', use_last_error=True)
        self._k32.PowerCreateRequest.argtypes = [c.POINTER(REASON_CONTEXT)]
        self._k32.PowerCreateRequest.restype = wt.HANDLE
        self._k32.PowerSetRequest.argtypes = [wt.HANDLE, c.c_int]
        self._k32.PowerSetRequest.restype = wt.BOOL
        self._k32.PowerClearRequest.argtypes = [wt.HANDLE, c.c_int]
        self._k32.PowerClearRequest.restype = wt.BOOL
        self._k32.CloseHandle.argtypes = [wt.HANDLE]
        self._k32.CloseHandle.restype = wt.BOOL
        self._k32.SetThreadExecutionState.argtypes = [wt.DWORD]
        self._k32.SetThreadExecutionState.restype = wt.DWORD

    def acquire(self) -> dict:
        """Acquire SystemRequired + ExecutionRequired (Modern Standby) without DisplayRequired."""
        self._released = False
        self.last_errors.clear()
        ctx = REASON_CONTEXT()
        ctx.Version = POWER_REQUEST_CONTEXT_VERSION
        ctx.Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING
        ctx.Reason.SimpleReasonString = self.reason

        h = self._k32.PowerCreateRequest(c.byref(ctx))
        if h and h != INVALID_HANDLE_VALUE:
            self._handle = h
            for req_type, name in (
                (PowerRequestSystemRequired, 'SystemRequired'),
                (PowerRequestExecutionRequired, 'ExecutionRequired'),
            ):
                if self._k32.PowerSetRequest(self._handle, req_type):
                    self._active_types.append(req_type)
                else:
                    err = c.get_last_error()
                    self.last_errors.append(f'PowerSetRequest({name}) failed err={err}')
        else:
            err = c.get_last_error()
            self.last_errors.append(f'PowerCreateRequest failed err={err}')

        prev = self._k32.SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)
        if prev != 0:
            self._exec_state_active = True
        else:
            self.last_errors.append('SetThreadExecutionState(ES_CONTINUOUS|ES_SYSTEM_REQUIRED) returned 0')

        atexit.register(self.release)
        return self.status()

    def release(self) -> dict:
        """Idempotently clear all power requests and restore normal host standby behavior."""
        if self._released:
            return self.status()
        self._released = True

        if self._handle:
            for req_type in list(self._active_types):
                try:
                    self._k32.PowerClearRequest(self._handle, req_type)
                except Exception:
                    pass
            self._active_types.clear()
            try:
                self._k32.CloseHandle(self._handle)
            except Exception:
                pass
            self._handle = None

        if self._exec_state_active:
            try:
                self._k32.SetThreadExecutionState(ES_CONTINUOUS)
            except Exception:
                pass
            self._exec_state_active = False

        return self.status()

    def status(self) -> dict:
        return {
            'active': bool(self._active_types or self._exec_state_active),
            'system_required': PowerRequestSystemRequired in self._active_types,
            'execution_required_modern_standby': PowerRequestExecutionRequired in self._active_types,
            'display_required': False,
            'allow_screen_off_and_lock': True,
            'thread_execution_state_active': self._exec_state_active,
            'handle_open': self._handle is not None,
            'errors': list(self.last_errors),
        }

    def __enter__(self) -> 'HostPowerGuard':
        self.acquire()
        return self

    def __exit__(self, _exc_type, _exc, _tb) -> bool:
        self.release()
        return False


if __name__ == '__main__':
    if '--self-test' in sys.argv:
        g = HostPowerGuard('SVMetal v0.8.2 power_guard self-test')
        st_acq = g.acquire()
        st_rel = g.release()
        ok = (
            st_acq['active']
            and st_acq['system_required']
            and st_acq['execution_required_modern_standby']
            and not st_acq['display_required']
            and st_acq['allow_screen_off_and_lock']
            and not st_rel['active']
            and not st_rel['handle_open']
        )
        print(json.dumps({'ok': ok, 'acquired': st_acq, 'released': st_rel}, indent=2))
        sys.exit(0 if ok else 1)
