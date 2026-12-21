# Verification Evidence Summary

SVMetal separates test claims into four strict tiers so reviewers and users know exactly what has been proven on the **clean public `v0.8.2-alpha.2` rebuild** versus what remains **unverified** or belongs only to earlier internal R&D runs.

---

## Tier 1 — Automated CI, Host & Simulation Tests (Reproducible Without macOS)

- **GitHub Actions CI (`.github/workflows/ci.yml`, `windows-latest`, 4/4 PASS)**:
  - `Lint, Privacy & Guest Agent Checks`: Python `py_compile`, PowerShell AST + UTF-8 BOM check, Perl/Bash guest script syntax check, and full privacy/license audit (`scripts/Audit-PublicRelease.py`, 0 leaks).
  - `Manager Windows Build, Hub Self-Test & Release Checksums`: Clean Roslyn build of `SVMetalManager.exe` (0 errors, 0 warnings), `--hub-self-test` (loopback auth, command whitelist, multi-word OSK redaction, full 8-file OTA bundle SHA-256 verification, protected disk path guards).
  - `Core Regression Tests, Tools ISO & Setup Behavior`: `test_v082_stability_guard.py` (**12/12 PASS**), `test_svtransfer_e2e.py --ci`, `Build-ToolsIso.ps1` + `verify_iso.py`, `Setup-SVMetal.ps1 -CheckOnly` positive/negative behavior, and Unicode/space path tests.
  - `Upstream Patch Stack & Reims Core Build Verification`: Sequential temporary `git worktree` verification of `reims-vgpu` patches (`0001`–`0003`) + pinned `metal2vulkan` crate override + full Cargo release build of `reims_vgpu_c.dll`.
- **Core v0.8.2 Stability & Security Guard Suite (`core/tests/test_v082_stability_guard.py`) — 12/12 PASS (verified on both Python 3.10.11 & 3.12)**:
  1. `power_guard_modern_standby`: Win32 `PowerCreateRequest` (`PowerRequestSystemRequired` + `PowerRequestExecutionRequired`, `DisplayRequired=false`) + release + abnormal-kill kernel auto-release.
  2. `incremental_event_log_xpath`: Monotonic `EventRecordID > cursor` XPath query on live Windows `System` Event Log.
  3. `monotonic_wall_clock_jump`: Immunity to `-2h` and `+2h` wall-clock steps.
  4. `standby_wake_delay_and_15s_stale`: `7.13 s` / `12.0 s` wake delays survive with warning; `15.2 s` triggers `HEARTBEAT_STALE` -> `GRACEFUL_ACPI`.
  5. `monitor_and_observer_exit`: Immediate dead-PID detection (`MONITOR_EXITED` / `OBSERVER_EXITED`) -> `GRACEFUL_ACPI`.
  6. `hardware_fault_injection`: `WATCHDOG` `STOP.txt` and `nvlddmkm` `ALERT` immediately trigger `EMERGENCY_HALT` and interrupt ACPI grace windows.
  7. `guard_alive_concurrent_sharing_stress`: 150 concurrent `Write-GuardAlive` writes under `FileShare.Read` contention (`WRITES_OK=150 EMPTY=0`).
  8. `acpi_grace_no_self_interrupt`: Non-hardware `STOP.txt` tags never self-interrupt `GRACEFUL_ACPI`; real hardware `STOP.txt` still interrupts immediately.
  9. `pid_reuse_protection`: `guard.alive` `start_ticks` rejects OS PID reuse via Win32 `GetProcessTimes` FILETIME comparison.
  10. `secret_redaction_cmd_and_env`: Multi-word Apple SMC OSK (with spaces/parentheses) and Bearer tokens scrubbed across `cmd.json` and `env.txt`.
  11. `validation_marker_fingerprint_invalidation`: `schema: 2` Check/Firmware markers invalidate automatically on GPU UUID, driver version, profile, DLL, or manifest changes.
  12. `atomic_disk_lock_and_stale_recovery`: Atomic `O_CREAT | O_EXCL` exclusive disk lock, dead-PID stale recovery, and defensive rejection of non-`.lock` or oversized (`> 64 KiB`) paths.

---

## Tier 2 — Public `v0.8.2-alpha.2` Clean Rebuild: Real Host GPU & Real macOS Acceptance

Built from scratch from the public `release/alpha.2` source tree in an isolated test directory (zero reused internal `reims_vgpu_c.dll` or `SVMetalManager.exe`), verified on Windows 11 x64 + **NVIDIA GeForce RTX 5060 Ti** (`10DE:2D04`, driver `617.42`, TB4 eGPU) + independent cold-copied licensed macOS virtual disk:

### 2.1 Real Host & Diskless Firmware Verification (`Check` + `Firmware`)
- Medium-Integrity (`runas /trustlevel:0x20000`, `admin=False`, `S-1-16-8192`) `Check` & `Firmware` (`2560×1600 @ 120Hz`) **PASSED** (`exit=0`, `STOP.txt` absent, `schema: 2` fingerprints verified, `Collect-NVIDIA.ps1` diagnostic bundle verified `0` secret leaks).

### 2.2 Real macOS Interactive Acceptance (`20261221-152100-A-Guest`, `291.86 s` / ~4m 52s)

**Passed (12 / 19 items — user-confirmed + corroborated by raw logs)**:
1. **Manager normal launch** (with Medium-IL token drop & UAC independent monitor)
2. **macOS normal desktop boot** (`reims-vgpu 85d71eb0...-dirty on metal2vulkan 1d75f200...`, NVIDIA `nvoglv64.dll`)
3. **`2560×1600 @ 120Hz`** (scanout & present input `2560×1600`, `mhz=120000`, peak **`120.2 FPS`** guest new / **`120.2 FPS`** host unique in `MAILBOX` mode, `11,400+` frames presented)
4. **Window, fullscreen, and resize scaling** (observed live host swapchain resize `2288×1432` -> `1276×1462`, `ok=true`)
5. **Audio playback** (`virtio-sound` + `dsound`, `48000 Hz / 2ch / 16bit`, `35,664 B` ring buffer, `51` placements, `dsound_gaps = 0`, `dsound_errors = 0`, clean release)
6. **NAT networking & local proxy**
7. **Bidirectional text clipboard** (`clipboard.log` confirmed `win->mac` + `mac->win` sync, `0` plaintext logged)
8. **Single-file drag-and-drop** (`transfer.log` confirmed completed transfer)
9. **Multi-file & folder drag-and-drop** (`transfer.log` confirmed completed transfers, clean engine stop)
10. **Manager live performance monitoring** (`297` NVML samples: temp `28–38°C` avg `32.67°C`, avg power `4.54–36.05 W` avg `14.21 W`, VRAM `357–1,816 MiB` avg `993.6 MiB`, GPU util max `73%`, `PCIe Replay = 0`, `Replay Rollover = 0`, `0` Device Lost, `0` WATCHDOG)
11. **Lock screen / display-off survival** (`Modern Standby` `PowerGuard` active with `allow_screen_off_and_lock=true`, `monitor_max_delay = 0.766 s`, `monitor_delay_warn_count = 0`)
12. **Clean guest shutdown** (`exit=0`, QMP `SHUTDOWN {"guest": true, "reason": "guest-shutdown"}`, `PowerGuard` released, `active-session.json` and `.svmetal.lock` cleaned up, `0` secret leaks across run logs)

**Unverified on `v0.8.2-alpha.2` (7 / 19 items — explicitly NOT claimed as passed)**:
1. **macOS System Information "Metal 3" UI check** *(objective log note: `qemu.log` confirmed `72,757` Metal-to-Vulkan completion handlers executed on RTX 5060 Ti with `p50 0.006 ms` / `p99 0.057 ms` and `0` over 16 ms, plus `15,297` textures cleared with `0 MiB` leaked at exit, but explicit macOS UI "Metal 3" inspection was not performed in this session)*
2. **Unified Guest Agent live connection & OTA update** *(Manager Guest Hub started cleanly on `127.0.0.1:18095`, but live guest pairing/update was not exercised in this run)*
3. **30-minute continuous run** (this acceptance run lasted `4m 52s`)
4. **60-minute continuous run**
5. **120-minute continuous run**
6. **Long-run zero unexpected exit / zero GPU drop** (only short-run `4m 52s` zero-drop verified on `alpha.2`)
7. **Post-shutdown restart / second boot verification**

---

## Tier 3 — Historical Internal R&D Reference (NOT Attributed to `v0.8.2-alpha.2`)

For historical engineering context only (strictly separate from the clean public `v0.8.2-alpha.2` build):
- An earlier internal R&D `v0.8.2` build on the same RTX 5060 Ti ran continuously for **2 h 08 min (`7,700 s`)** at `2560×1600 @ 120Hz` (`7,221` NVML samples, max `52.0°C`, max `37.49 W`, max VRAM `2,371 MiB`, `PCIe Replay = 0`, `0` Device Lost, `dsound_errors = 0`, peak `120.7 FPS`, surviving 29 transient `5.0–5.2 s` heartbeat delays).
- **Important**: That 2-hour soak result belongs exclusively to the earlier internal R&D build and **is NOT counted as a `v0.8.2-alpha.2` clean-rebuild soak pass**.

---

## Tier 4 — Next Milestone (Not Yet Verified)

- **Core `v0.9.0` + Manager `v0.3.0` — Logic Pro & Music Production Focus**:
  - Dedicated low-latency audio evaluation, CoreMIDI / USB MIDI / USB Audio passthrough, multi-hour soak on clean public builds, and real Logic Pro multi-track workflow validation.
