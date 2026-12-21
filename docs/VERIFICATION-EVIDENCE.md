# Verification Evidence Summary

SVMetal separates test claims into four strict tiers so reviewers and users know exactly what has been proven vs. what remains pending.

## Tier 1 — Automated Host & Simulation Tests (Reproducible Without macOS)

- **Core v0.8.2 Stability Guard Suite (`core/tests/test_v082_stability_guard.py`) — 8/8 PASS**:
  1. `power_guard_modern_standby`: Verified Win32 `PowerCreateRequest` + `PowerRequestSystemRequired` + `PowerRequestExecutionRequired` (`DisplayRequired=false`), clean release, and kernel auto-release after abnormal process termination.
  2. `incremental_event_log_xpath`: Verified monotonic `EventRecordID > cursor` XPath queries on live Windows `System` Event Log (~85–95 ms delta, ~46–48 ms no-op, strictly ascending, 0 missed records).
  3. `monotonic_wall_clock_jump`: Verified immunity to `-2h` and `+2h` wall-clock steps.
  4. `standby_wake_delay_and_15s_stale`: Verified `7.13 s` and `12.0 s` wake delays survive with warning only, while `15.2 s` triggers `HEARTBEAT_STALE` -> `GRACEFUL_ACPI`.
  5. `monitor_and_observer_exit`: Verified immediate detection of dead monitor PID (`MONITOR_EXITED`) and observer exit (`OBSERVER_EXITED`) -> `GRACEFUL_ACPI`.
  6. `hardware_fault_injection`: Verified `WATCHDOG` `STOP.txt` and `nvlddmkm` `ALERT` immediately trigger `EMERGENCY_HALT` and interrupt an in-progress ACPI grace window.
  7. `guard_alive_concurrent_sharing_stress`: Verified 150 concurrent `Write-GuardAlive` writes under heavy `File.ReadAllText` (`FileShare.Read`) contention -> `WRITES_OK=150 EMPTY=0`.
  8. `acpi_grace_no_self_interrupt`: Verified non-hardware tags (`[MONITOR_EXITED]`, `[HEARTBEAT_STALE]`, `[OBSERVER_EXITED]`) never self-interrupt `GRACEFUL_ACPI`, while real hardware `STOP.txt` still interrupts immediately.
- **SVMetal Manager v0.2.4 Automated Self-Tests — PASS**:
  - `--hub-self-test`: Loopback `127.0.0.1` auth (`401` on missing token), pairing token, command whitelist rejecting `exec_shell` and path traversal, bundle SHA-256 download, protected read-only disk path guards.
  - `--smoke-test`: All 13 WPF pages rendered at 175% DPI (`168 PPI`), live Dark/Light theme switching, adapter discovery (`v0.8.2`), and live telemetry sampling.

## Tier 2 — Real macOS Interactive Acceptance (Manual, User-Executed)

Verified on Windows 11 x64 + NVIDIA GeForce RTX 5060 Ti (`10DE:2D04`) + macOS Tahoe 26.7.4:
- `1280×720`, `1920×1080`, `2560×1600` native display, window resize/maximize/restore/minimize, fullscreen toggle, mouse pointer & scroll wheel.
- System alert audio, YouTube playback, stereo L/R channels, A/V sync.
- QEMU SLIRP NAT networking, optional host local proxy, web browsing, App Store access.
- Graphical Finder installation via `Install SVMetal Agent.app`, online Manager Guest Hub connection, live macOS CPU & Memory telemetry, bidirectional UTF-8 clipboard (`Win+C`/`Win+V`), and clean guest shutdown.
- Single file, multi-file, and recursive folder drag-and-drop verified on v0.7.9.1 (v0.8.1+ fixed port exclusivity / orphan-process regression).

## Tier 3 — Peak Measured Performance (Not Continuous Average)

- Measured during real macOS `2560×1600 @ 120Hz` session on NVIDIA GeForce RTX 5060 Ti:
  - Peak guest new frame rate: **`120.7 FPS`**; peak host unique present rate: **`120.6 FPS`** (`MAILBOX` present mode).
  - Vulkan present acquire ~`0.03–0.21 ms`, present submit ~`0.35–0.97 ms`.

## Tier 4 — Long-Term Stability & Music Workflow (Distinguishing Live R&D Build vs. Public Rebased Build)

- **Live R&D Build `v0.8.2` + Manager `v0.2.4` (>= 2-Hour Continuous Stability) — VERIFIED PASS (2.14+ Hours)**:
  - Continuous real macOS Tahoe session (`2560×1600 @ 120Hz`, windowed, RTX 5060 Ti): **`7,700 s` (`2 h 08 min`)** elapsed and running cleanly.
  - `7,221` consecutive NVML samples: max `52.0°C` (avg `35.8°C`), max avg power `37.49 W`, max VRAM `2,371 MiB`, `PCIe Replay = 0`, `PCIe Rollover = 0`.
  - `0` `ERROR_DEVICE_LOST`, `0` new `WATCHDOG` dumps, `0` `STOP.txt` locks, `dsound_errors = 0` (`48000Hz/2ch/16bit`).
  - Survived **`29` transient `5.0–5.2 s` heartbeat delays** without a single false lock or forced shutdown (confirming Core `v0.8.2`'s 15s monotonic guard + `FileShare.ReadWrite` fix).
- **Public Rebased Open-Source Core Build (`85d71eb0` + `0001`–`0003`) — Build, Unit Tests & ABI Parity Verified (Real-Guest Boot Pending)**:
  - Verified via fresh offline Cargo release build of `reims_vgpu_c.dll` (`28,832,768 B`), Rust unit tests (`reims-vgpu-graphics` PASS, `reims-vgpu-window` 217/217 PASS, `reims-vgpu-vulkan` 4/4 PASS, `reims-vgpu` perf tracker PASS), PE C-ABI export table parity (`44/44` identical exported names), and zero hardcoded personal UUID bytes.
  - **Strict Honesty Note**: C-ABI export parity proves binary link compatibility with QEMU, **NOT full runtime behavioral equivalence**. Independent real-macOS runtime boot verification of the freshly rebased public DLL is tracked as the next post-alpha milestone.
- **Restart Persistence of All Guest Enhancements**: Pending full post-reboot re-verification pass.
- **Logic Pro / CoreMIDI / Multi-Track Audio Production**: **NOT YET VERIFIED (Alpha / Pre-Release).**
