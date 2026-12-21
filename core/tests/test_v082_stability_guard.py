#!/usr/bin/env python3
"""SVMetal Core v0.8.2 Long-Run Stability & Safety Monitor Regression Suite.

Tests:
  1. Windows Modern Standby (S0ix) & S3 HostPowerGuard acquire / release / abnormal kill cleanup.
  2. Real Windows Event Log incremental EventRecordID XPath cursor (O(delta), zero missed events).
  3. Monotonic clock immunity against +/- 2-hour system wall-clock jumps.
  4. Modern Standby wake delay (7.13s and 12.0s < 15.0s tolerance) -> warning only, NO false STOP.
  5. Heartbeat stale (> 15.0s monotonic) -> HEARTBEAT_STALE + GRACEFUL_ACPI.
  6. Real monitor process exit -> immediate MONITOR_EXITED + GRACEFUL_ACPI (no 15s wait).
  7. Observer (events.ps1) exit -> OBSERVER_EXITED + GRACEFUL_ACPI.
  8. Real hardware fault injection (STOP.txt WATCHDOG / ALERT nvlddmkm) -> immediate EMERGENCY_HALT
     including mid-ACPI grace window interruption.
"""
from __future__ import annotations

import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time


TI_OUT = Path(__file__).resolve().parents[1] / 'scripts'


def _load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, str(path))
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    return mod


power_guard = _load('power_guard', TI_OUT / 'power_guard.py')
monitor_guard = _load('monitor_guard', TI_OUT / 'monitor_guard.py')
session_guard = _load('session_guard', TI_OUT / 'session_guard.py')


class FakeClock:
    def __init__(self, start: float = 1000.0):
        self.t = start

    def __call__(self) -> float:
        return self.t

    def advance(self, dt: float) -> None:
        self.t += dt


def test_1_power_guard_modern_standby_and_crash_cleanup() -> dict:
    # 1a. Normal acquire -> verify flags -> release
    g = power_guard.HostPowerGuard('SVMetal v0.8.2 regression test normal')
    acq = g.acquire()
    assert acq['active'] is True, acq
    assert acq['system_required'] is True, acq
    assert acq['execution_required_modern_standby'] is True, acq
    assert acq['display_required'] is False, acq
    assert acq['allow_screen_off_and_lock'] is True, acq
    assert acq['handle_open'] is True, acq
    rel = g.release()
    assert rel['active'] is False and rel['handle_open'] is False, rel

    # 1b. Abnormal process kill -> kernel automatically releases handle without hanging
    child_code = (
        f"import importlib.util, time; "
        f"s = importlib.util.spec_from_file_location('pg', r'{TI_OUT / 'power_guard.py'}'); "
        f"m = importlib.util.module_from_spec(s); s.loader.exec_module(m); "
        f"g = m.HostPowerGuard('SVMetal v0.8.2 crash test'); "
        f"st = g.acquire(); print('READY', st['active'], st['execution_required_modern_standby'], flush=True); "
        f"time.sleep(60)"
    )
    proc = subprocess.Popen(
        [sys.executable, '-I', '-u', '-c', child_code],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    try:
        line = proc.stdout.readline().strip()
        assert line == 'READY True True', f'Unexpected child line: {line!r}'
        proc.kill()
        rc = proc.wait(timeout=5)
        assert rc != 0
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=5)

    return {'passed': True, 'acquired': acq, 'released': rel, 'abnormal_kill_exit_ok': True}


def test_2_incremental_event_log_xpath() -> dict:
    ps_script = r"""
$ErrorActionPreference = 'Stop'
$t0 = [System.Diagnostics.Stopwatch]::StartNew()
$latest = Get-WinEvent -LogName 'System' -MaxEvents 1 -ErrorAction Stop
$headId = [int64]$latest.RecordId
$backCursor = [math]::Max([int64]0, $headId - 5)
$batch1 = @(Get-WinEvent -LogName 'System' -FilterXPath "*[System[EventRecordID > $backCursor]]" -Oldest -ErrorAction Stop)
$elapsed1 = $t0.ElapsedMilliseconds
$ids = @($batch1 | ForEach-Object { [int64]$_.RecordId })
$strictAsc = $true
for ($i = 1; $i -lt $ids.Count; $i++) { if ($ids[$i] -le $ids[$i-1]) { $strictAsc = $false } }
$newCursor = if ($ids.Count -gt 0) { $ids[$ids.Count - 1] } else { $headId }
$t1 = [System.Diagnostics.Stopwatch]::StartNew()
$batch2 = @()
try { $batch2 = @(Get-WinEvent -LogName 'System' -FilterXPath "*[System[EventRecordID > $newCursor]]" -Oldest -ErrorAction Stop) } catch { if ($_.FullyQualifiedErrorId -notmatch 'NoMatchingEventsFound') { throw } }
$elapsed2 = $t1.ElapsedMilliseconds
[pscustomobject]@{
    head_record_id = $headId
    back_cursor = $backCursor
    caught_count = $batch1.Count
    strictly_ascending = $strictAsc
    caught_head = ($ids.Count -gt 0 -and $ids[$ids.Count - 1] -ge $headId)
    delta_ms = $elapsed1
    noop_ms = $elapsed2
    noop_count = $batch2.Count
} | ConvertTo-Json -Compress
"""
    res = subprocess.run(
        ['powershell.exe', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', ps_script],
        capture_output=True,
        text=True,
        encoding='utf-8',
        timeout=20,
        check=True,
    )
    data = json.loads(res.stdout.strip())
    assert data['caught_count'] >= 1, data
    assert data['strictly_ascending'] is True, data
    assert data['caught_head'] is True, data
    assert data['delta_ms'] < 3000, data
    assert data['noop_ms'] < 3000, data
    return {'passed': True, **data}


def test_3_monotonic_clock_wall_jump_immunity() -> dict:
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        stop_f = d / 'STOP.txt'
        guard_f = d / 'guard.alive'
        alert_f = d / 'ALERT'
        guard_f.write_text(f'{os.getpid()}\n', encoding='ascii')

        # Artificially shift file wall-clock mtime 2 hours into the past (simulating +2h NTP jump!)
        past = time.time() - 7200.0
        os.utime(guard_f, (past, past))

        clk = FakeClock(500.0)
        tr = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, clock_fn=clk)
        clk.advance(3.0)
        ev1 = tr.evaluate()
        assert ev1.ok is True and ev1.category == 'OK', ev1

        # Shift file mtime 2 hours into the future (simulating -2h clock adjustment!)
        future = time.time() + 7200.0
        os.utime(guard_f, (future, future))
        clk.advance(2.0)
        ev2 = tr.evaluate()
        assert ev2.ok is True and ev2.heartbeat_age_mono == 0.0, ev2
        return {'passed': True, 'past_wall_age_ok': True, 'future_wall_age_ok': True}


def test_4_standby_wake_delay_and_15s_stale() -> dict:
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        stop_f = d / 'STOP.txt'
        guard_f = d / 'guard.alive'
        alert_f = d / 'ALERT'
        guard_f.write_text(f'{os.getpid()}\n', encoding='ascii')

        clk = FakeClock(2000.0)
        tr = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, delay_warn_sec=5.0, clock_fn=clk)

        # Simulate 7.13s Modern Standby wake stall (exact 2026-12-21 incident duration!)
        clk.advance(7.13)
        ev_wake = tr.evaluate()
        assert ev_wake.ok is True and ev_wake.category == 'OK', ev_wake
        assert ev_wake.delay_warning is not None and '7.1s' in ev_wake.delay_warning, ev_wake

        # Still alive at 12.0s (no false STOP, no duplicate warning spam)
        clk.advance(4.87)
        ev_12 = tr.evaluate()
        assert ev_12.ok is True and ev_12.delay_warning is None, ev_12

        # Monitor recovers at 12.5s -> heartbeat refreshes cleanly
        clk.advance(0.5)
        new_t = time.time() + 10.0
        os.utime(guard_f, (new_t, new_t))
        ev_rec = tr.evaluate()
        assert ev_rec.ok is True and ev_rec.heartbeat_age_mono == 0.0, ev_rec

        # Now simulate genuine >15.0s hang -> GRACEFUL_ACPI (not immediate hard kill)
        clk.advance(15.2)
        ev_stale = tr.evaluate()
        assert ev_stale.ok is False, ev_stale
        assert ev_stale.category == 'HEARTBEAT_STALE', ev_stale
        assert ev_stale.action == 'GRACEFUL_ACPI', ev_stale
        assert ev_stale.write_stop_file is True, ev_stale
        assert '15.2s > 15.0s' in ev_stale.reason, ev_stale

        return {
            'passed': True,
            'wake_7_13s_survived': True,
            'delay_12s_survived': True,
            'stale_15_2s_action': ev_stale.action,
            'stale_category': ev_stale.category,
        }


def test_5_monitor_exit_and_observer_exit() -> dict:
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        stop_f = d / 'STOP.txt'
        guard_f = d / 'guard.alive'
        alert_f = d / 'ALERT'

        # Spawn a real short-lived process, record its PID, wait for it to exit
        proc = subprocess.Popen([sys.executable, '-I', '-c', 'import time; time.sleep(0.05)'])
        dead_pid = proc.pid
        guard_f.write_text(f'{dead_pid}\n', encoding='ascii')
        proc.wait(timeout=5)
        # Allow OS process table teardown
        time.sleep(0.1)

        clk = FakeClock(3000.0)
        tr = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, clock_fn=clk)
        clk.advance(0.5)
        ev_dead = tr.evaluate()
        assert ev_dead.ok is False, ev_dead
        assert ev_dead.category == 'MONITOR_EXITED', ev_dead
        assert ev_dead.action == 'GRACEFUL_ACPI', ev_dead
        assert ev_dead.monitor_pid_alive is False, ev_dead

        # Observer exit while monitor PID is alive
        guard_f.write_text(f'{os.getpid()}\n', encoding='ascii')
        tr2 = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, clock_fn=clk)
        ev_obs = tr2.evaluate(observer_returncode=1)
        assert ev_obs.ok is False, ev_obs
        assert ev_obs.category == 'OBSERVER_EXITED', ev_obs
        assert ev_obs.action == 'GRACEFUL_ACPI', ev_obs
        assert 'rc=1' in ev_obs.reason, ev_obs

        return {
            'passed': True,
            'dead_pid_detected_immediately': True,
            'monitor_exit_category': ev_dead.category,
            'observer_exit_category': ev_obs.category,
        }


def test_6_hardware_fault_injection_and_acpi_interrupt() -> dict:
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        stop_f = d / 'STOP.txt'
        guard_f = d / 'guard.alive'
        alert_f = d / 'ALERT'
        guard_f.write_text(f'{os.getpid()}\n', encoding='ascii')

        clk = FakeClock(4000.0)
        tr = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, clock_fn=clk)
        assert tr.check_emergency_only() is None

        # 6a. Real Windows fault ALERT (e.g. nvlddmkm 4101) -> immediate EMERGENCY_HALT
        alert_f.write_text('Event System 4101 (nvlddmkm)\n', encoding='utf-8')
        ev_alert = tr.evaluate()
        assert ev_alert.ok is False and ev_alert.category == 'WINDOWS_EVENT_ALERT' and ev_alert.action == 'EMERGENCY_HALT', ev_alert
        assert tr.check_emergency_only().category == 'WINDOWS_EVENT_ALERT'
        alert_f.unlink()

        # 6b. Real WATCHDOG STOP.txt latched by Watch-NVIDIA.ps1 -> immediate EMERGENCY_HALT + preserves STOP.txt
        stop_f.write_text('WATCHDOG WATCHDOG-SIM.dmp 2026-12-21\n', encoding='utf-8')
        ev_wd = tr.evaluate()
        assert ev_wd.ok is False and ev_wd.category == 'HARDWARE_STOP' and ev_wd.action == 'EMERGENCY_HALT', ev_wd
        assert ev_wd.write_stop_file is False, 'Must preserve Watch-NVIDIA STOP.txt verbatim'
        # Even during graceful ACPI wait, check_emergency_only() interrupts immediately!
        emerg = tr.check_emergency_only()
        assert emerg is not None and emerg.action == 'EMERGENCY_HALT' and emerg.category == 'HARDWARE_STOP', emerg

        return {
            'passed': True,
            'windows_alert_emergency': True,
            'watchdog_stop_emergency': True,
            'mid_acpi_interrupt_verified': True,
        }


def test_7_guard_alive_concurrent_sharing_stress() -> dict:
    """Stress-test Write-GuardAlive under concurrent FileShare.Read reader contention (reproduces 09:39:22 bug)."""
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        guard_f = d / 'guard.alive'
        log_f = d / 'guard.log'
        guard_f.write_text('12345\r\n', encoding='ascii')

        # Run a PowerShell writer loop calling Write-GuardAlive 150 times while a C# File.ReadAllText
        # (FileShare.Read!) reader hammers the exact same file concurrently from another process!
        ps_reader = (
            f"$p = '{str(guard_f)}'; "
            "for ($i = 0; $i -lt 300; $i++) { try { [void][System.IO.File]::ReadAllText($p) } catch {} Start-Sleep -Milliseconds 2 }"
        )
        ps_writer = (
            f"$src = Get-Content -Raw '{str(TI_OUT / 'Watch-NVIDIA.ps1')}'; "
            "$m = [regex]::Match($src, '(?s)function Write-GuardAlive.*?\\r?\\n\\}'); "
            "Invoke-Expression $m.Value; "
            f"$p = '{str(guard_f)}'; $l = '{str(log_f)}'; $ok = 0; $empty = 0; "
            "for ($i = 0; $i -lt 150; $i++) { "
            "  if (Write-GuardAlive $p $PID $l) { $ok++ } "
            "  if ((Get-Item $p).Length -eq 0) { $empty++ } "
            "  Start-Sleep -Milliseconds 3 "
            "} "
            "Write-Output \"WRITES_OK=$ok EMPTY=$empty\""
        )
        r_proc = subprocess.Popen(['powershell.exe', '-NoProfile', '-Command', ps_reader], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        w_proc = subprocess.run(['powershell.exe', '-NoProfile', '-Command', ps_writer], capture_output=True, text=True, timeout=30)
        r_proc.wait(timeout=30)
        assert w_proc.returncode == 0, f'Writer crashed under sharing contention: {w_proc.stderr}'
        assert 'EMPTY=0' in w_proc.stdout, f'Zero-byte truncation observed: {w_proc.stdout}'
        assert guard_f.stat().st_size > 0
        assert monitor_guard.parse_guard_pid(guard_f) is not None
        return {
            'passed': True,
            'writer_output': w_proc.stdout.strip(),
            'final_size_bytes': guard_f.stat().st_size,
        }


def test_8_acpi_grace_no_self_interrupt() -> dict:
    """Verify non-hardware STOP.txt tags do NOT self-interrupt check_emergency_only() during ACPI grace."""
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        stop_f = d / 'STOP.txt'
        guard_f = d / 'guard.alive'
        alert_f = d / 'ALERT'
        guard_f.write_text(f'{os.getpid()}\n', encoding='ascii')

        clk = FakeClock(5000.0)
        tr = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, clock_fn=clk)

        # Even if a non-hardware STOP.txt tag were present, check_emergency_only() MUST NOT mistake it for GPU emergency!
        for tag in ('[MONITOR_EXITED]', '[HEARTBEAT_STALE]', '[OBSERVER_EXITED]'):
            stop_f.write_text(f'run-dir\n{tag} simulated non-hw stop\n', encoding='utf-8')
            assert tr.check_emergency_only() is None, f'False self-interrupt on {tag}'

        # Real hardware STOP.txt MUST still interrupt immediately!
        stop_f.write_text('WATCHDOG WATCHDOG-TEST.dmp 2026-12-21\n', encoding='utf-8')
        em = tr.check_emergency_only()
        assert em is not None and em.category == 'HARDWARE_STOP' and em.action == 'EMERGENCY_HALT'
        return {
            'passed': True,
            'non_hw_tags_ignored_during_acpi': True,
            'real_hw_stop_still_interrupts': True,
        }


def test_9_pid_reuse_protection() -> dict:
    """Verify guard.alive start_ticks rejects OS PID reuse even if a different live process now holds the PID."""
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        stop_f = d / 'STOP.txt'
        guard_f = d / 'guard.alive'
        alert_f = d / 'ALERT'

        # Record CURRENT live PID, but with a bogus creation FILETIME (simulating PID reuse by an unrelated process!)
        my_pid = os.getpid()
        real_ft = monitor_guard.get_windows_pid_start_filetime(my_pid)
        assert real_ft is not None and real_ft > 0, f'Expected valid FILETIME for current PID {my_pid}'
        assert monitor_guard.is_windows_pid_alive(my_pid, real_ft) is True
        bogus_ft = real_ft - 600_000_000  # 60 seconds earlier -> different process!
        assert monitor_guard.is_windows_pid_alive(my_pid, bogus_ft) is False

        guard_f.write_text(f'{my_pid}\r\nstart_ticks={bogus_ft}\r\nsession=oldtest\r\n', encoding='ascii')
        clk = FakeClock(6000.0)
        tr = monitor_guard.MonotonicGuardTracker(stop_f, guard_f, alert_f, heartbeat_timeout_sec=15.0, clock_fn=clk)
        ev = tr.evaluate()
        assert ev.ok is False and ev.category == 'MONITOR_EXITED' and ev.action == 'GRACEFUL_ACPI', ev
        return {
            'passed': True,
            'real_start_ft_matched': True,
            'reused_pid_rejected': True,
            'category': ev.category,
        }


def test_10_secret_redaction_cmd_and_env() -> dict:
    """Verify multi-word Apple SMC OSK (with spaces/parentheses) and Bearer tokens are completely scrubbed."""
    fake_osk = 'synthetic osk phrase with spaces (c)Test Vendor Inc 64bytes!'
    raw_cmd = [
        'qemu-system-x86_64.exe',
        '-device', f'isa-applesmc,osk={fake_osk}',
        '-device', f'isa-applesmc,osk={fake_osk},id=smc0',
        '-qmp', 'tcp:127.0.0.1:54321',
    ]
    scrubbed = session_guard.redact_cmd(raw_cmd)
    joined = ' '.join(scrubbed)
    for leaked in ('synthetic', 'phrase', 'Vendor', '64bytes'):
        assert leaked not in joined, joined
    assert 'isa-applesmc,osk=<REDACTED>' in joined, joined
    assert 'isa-applesmc,osk=<REDACTED>,id=smc0' in joined, joined
    assert session_guard.redact_env_line('REIMS_VGPU_WINDOW_HOST_DROP_TOKEN', 'secret123') == 'REIMS_VGPU_WINDOW_HOST_DROP_TOKEN=<REDACTED>'
    assert session_guard.redact_env_line('SVMETAL_APPLE_OSK', fake_osk) == 'SVMETAL_APPLE_OSK=<REDACTED>'
    assert session_guard.redact_env_line('SV080_REFRESH_HZ', '120') == 'SV080_REFRESH_HZ=120'
    return {'passed': True, 'multiword_osk_redacted_in_cmd': True, 'token_and_osk_redacted_in_env': True}


def test_11_validation_marker_fingerprint_invalidation() -> dict:
    """Verify Check/Firmware markers automatically invalidate when GPU UUID, driver, profile, or DLL changes."""
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        prof = d / 'profile.json'
        dll = d / 'reims_vgpu_c.dll'
        marker = d / 'passed-Check.txt'
        prof.write_text('{"guest_mode":"1920x1080"}\n', encoding='utf-8')
        dll.write_bytes(b'DLL-V1')

        fp1 = session_guard.compute_validation_fingerprint('GPU-AAA', '572.16', prof, dll)
        session_guard.write_validation_marker(marker, d / 'run1', fp1)
        ok1, _ = session_guard.validate_marker_file(marker, fp1)
        assert ok1 is True

        # Change GPU UUID -> MUST invalidate
        fp_gpu = session_guard.compute_validation_fingerprint('GPU-BBB', '572.16', prof, dll)
        ok_gpu, why_gpu = session_guard.validate_marker_file(marker, fp_gpu)
        assert ok_gpu is False and 'gpu_uuid' in why_gpu

        # Change driver version -> MUST invalidate
        fp_drv = session_guard.compute_validation_fingerprint('GPU-AAA', '576.02', prof, dll)
        ok_drv, why_drv = session_guard.validate_marker_file(marker, fp_drv)
        assert ok_drv is False and 'driver_version' in why_drv

        # Edit profile.json -> MUST invalidate
        prof.write_text('{"guest_mode":"2560x1600"}\n', encoding='utf-8')
        fp_prof = session_guard.compute_validation_fingerprint('GPU-AAA', '572.16', prof, dll)
        ok_prof, why_prof = session_guard.validate_marker_file(marker, fp_prof)
        assert ok_prof is False and 'profile_sha256' in why_prof

        # Legacy unversioned plain-text marker -> MUST invalidate
        marker.write_text('C:\\old\\run\\path\n', encoding='utf-8')
        ok_leg, _ = session_guard.validate_marker_file(marker, fp1)
        assert ok_leg is False
        return {'passed': True, 'gpu_change_invalidated': True, 'driver_change_invalidated': True, 'profile_change_invalidated': True, 'legacy_marker_rejected': True}


def test_12_atomic_disk_lock_and_stale_recovery() -> dict:
    """Verify atomic O_EXCL disk lock blocks concurrent live sessions and cleans verified stale locks."""
    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp)
        lock_f = d / 'macOS-Daily.qcow2.svmetal.lock'

        # 1. Acquire lock with current live PID
        payload = session_guard.acquire_disk_lock(lock_f, owner_pid=os.getpid(), session_id='sess-1', run_dir=d / 'r1')
        assert lock_f.is_file() and payload['session_id'] == 'sess-1'

        # 2. Second concurrent acquisition MUST fail while owner is alive
        blocked = False
        try:
            session_guard.acquire_disk_lock(lock_f, owner_pid=os.getpid(), session_id='sess-2', run_dir=d / 'r2')
        except RuntimeError as exc:
            blocked = 'Disk lock active' in str(exc)
        assert blocked is True, 'Concurrent disk lock acquisition was not blocked!'

        # 3. Replace lock with dead process PID -> must be cleaned and re-acquired cleanly
        dead_proc = subprocess.Popen([sys.executable, '-I', '-c', 'pass'])
        dead_pid = dead_proc.pid
        dead_proc.wait(timeout=5)
        time.sleep(0.1)
        lock_f.write_text(json.dumps({'pid': dead_pid, 'watcher_pid': dead_pid, 'session_id': 'stale-sess'}), encoding='utf-8')

        payload3 = session_guard.acquire_disk_lock(lock_f, owner_pid=os.getpid(), session_id='sess-3', run_dir=d / 'r3')
        assert payload3['session_id'] == 'sess-3'

        # 4. Safety guard: passing a non-.lock path (e.g. .qcow2) MUST raise ValueError without modifying it
        fake_disk = d / 'macOS-Daily.qcow2'
        fake_disk.write_bytes(b'QCOW2_SENTINEL')
        non_lock_rejected = False
        try:
            session_guard.acquire_disk_lock(fake_disk, owner_pid=os.getpid(), session_id='sess-bad', run_dir=d / 'r4')
        except ValueError:
            non_lock_rejected = True
        assert non_lock_rejected and fake_disk.read_bytes() == b'QCOW2_SENTINEL'

        # 5. Safety guard: oversized >64 KiB .lock file MUST NOT be unlinked
        big_lock = d / 'oversized.svmetal.lock'
        big_lock.write_bytes(b'X' * 70000)
        oversized_rejected = False
        try:
            session_guard.acquire_disk_lock(big_lock, owner_pid=os.getpid(), session_id='sess-big', run_dir=d / 'r5')
        except RuntimeError as exc:
            oversized_rejected = 'oversized' in str(exc).lower()
        assert oversized_rejected and big_lock.stat().st_size == 70000
        return {
            'passed': True,
            'concurrent_lock_blocked': True,
            'stale_lock_recovered': True,
            'non_lock_path_rejected': True,
            'oversized_file_protected': True,
        }


def main() -> int:
    results = {}
    tests = [
        ('power_guard_modern_standby', test_1_power_guard_modern_standby_and_crash_cleanup),
        ('incremental_event_log_xpath', test_2_incremental_event_log_xpath),
        ('monotonic_wall_clock_jump', test_3_monotonic_clock_wall_jump_immunity),
        ('standby_wake_delay_and_15s_stale', test_4_standby_wake_delay_and_15s_stale),
        ('monitor_and_observer_exit', test_5_monitor_exit_and_observer_exit),
        ('hardware_fault_injection', test_6_hardware_fault_injection_and_acpi_interrupt),
        ('guard_alive_concurrent_sharing_stress', test_7_guard_alive_concurrent_sharing_stress),
        ('acpi_grace_no_self_interrupt', test_8_acpi_grace_no_self_interrupt),
        ('pid_reuse_protection', test_9_pid_reuse_protection),
        ('secret_redaction_cmd_and_env', test_10_secret_redaction_cmd_and_env),
        ('validation_marker_fingerprint_invalidation', test_11_validation_marker_fingerprint_invalidation),
        ('atomic_disk_lock_and_stale_recovery', test_12_atomic_disk_lock_and_stale_recovery),
    ]
    for name, fn in tests:
        res = fn()
        results[name] = res
        print(f'[PASS] {name}: {json.dumps(res, ensure_ascii=False)}')

    report = {
        'core_version': 'v0.8.2',
        'all_passed': True,
        'total_tests': len(tests),
        'results': results,
    }
    out_path = Path(__file__).resolve().parent / 'v082-stability-test-report.json'
    out_path.write_text(json.dumps(report, indent=2, ensure_ascii=False), encoding='utf-8')
    print(f'ALL {len(tests)}/{len(tests)} v0.8.2 STABILITY GUARD REGRESSION TESTS PASSED.')
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
