# Verification Evidence Summary

SVMetal separates test claims into strict tiers so reviewers and users know exactly what has been proven in **CI**, **host/simulation tests**, **local R&D real-macOS sessions**, and **clean public builds** — versus what remains **unverified**.

---

## Tier 1 — Automated CI, Host & Unit Tests (Reproducible Without macOS)

- **GitHub Actions CI (`.github/workflows/ci.yml`, `windows-latest`, 4 jobs)**:
  1. **Lint, Privacy & Guest Agent Checks**:
     - `scripts/Audit-PublicRelease.py` (0 personal paths, 0 GPU UUIDs, 0 Apple OSK, 0 forbidden binaries, 0 PS 5.1 UTF-8 BOM errors; covers `.go`, `.mod`, `.sum`, `.ps1`, `.py`, `.cs`, `.patch`, etc.).
     - PowerShell 5.1 AST syntax check across all `.ps1` files; Python `py_compile` across all `.py` files.
     - Perl `-c` + Bash `-n` syntax check across all guest scripts and `Build-QemuAudio.sh`, plus `perl manager/guest-agent/svguest-agent.pl --self-test` (`v0.2.3`).
  2. **Core Regression Tests, NetProxy Go Build, Tools ISO & Setup**:
     - `core/tests/test_v082_stability_guard.py` (**12/12 PASS**: Modern Standby, incremental EventRecordID, monotonic clock jump, 15s stale, dead PID, hardware fault interrupt, FileShare contention, PID reuse, OSK redaction, `schema: 2` fingerprint invalidation, atomic disk lock).
     - `core/tests/test_v083_watch_display_regex.py` (**PASS**: stderr interleaving safe-lines vs genuine display violations).
     - `core/tests/test_v0841_audio_and_guard.py` (**PASS**: `studio`/`f32`/`s16`/`auto` sample-rate resolver + `Ti.ps1` power-warn popup vs thermal/PCIe hard-stop).
     - `core/tests/test_svtransfer_e2e.py --ci --headless` (**PASS**).
     - `core/services/netproxy/Build-NetProxy.ps1 -RunTests` (**PASS**: `go test -run ^TestTransparentProxyEndToEnd$` gVisor TCP/UDP/DNS/fail-closed E2E + `svnet_tproxy.exe` reproducible build & SHA-256).
     - `core/tools-iso/Build-ToolsIso.ps1` + `verify_iso.py` (`svmetal-tools-v0841.iso`, ECMA-119 + Joliet + SHA-256 + pure LF).
     - `Setup-SVMetal.ps1 -CheckOnly` (exit 2 without GPU, exit 0 with `-AllowNoGpu`) + Chinese/space path test.
  3. **Manager Windows Build (`v0.2.6`), Hub Self-Test & Release Checksums**:
     - Clean Roslyn `.NET Framework 4.8 x64` compile of `SVMetalManager.exe v0.2.6` + `--hub-self-test` + release ZIP/ISO/SHA256SUMS verification.
  4. **Upstream Patch Stacks & Reims Core Build**:
     - Sequential isolated `git worktree` verification of **all three** upstream patch stacks (`reims-vgpu`, `metal2vulkan`, and `qemu-reims-vgpu` `0001..0003`) + full Cargo release build of `reims_vgpu_c.dll` wired to pinned local `metal2vulkan`.

---

## Tier 2 — Local Host Audio Stress & C Unit Tests (v0.8.4 & v0.8.4.1)

Executed locally against the compiled patched `qemu-system-x86_64.exe` (Windows 11 x64):
- **C Unit Tests (`v0.8.4.1`)**: `test-audio-rate` **11/11 PASS**, `test-dsound-ring` **11/11 PASS**.
- **30-Minute Host WASAPI Loopback Stress (`v0.8.4`, under 6-core CPU contention)**:
  - `poll_p99 = 12.21 ms`, `poll_max = 17.96 ms`, `0` polls `> 20 ms`.
  - 29m 47s continuous `-67.90 dB` THD+N with `0` clicks after 1 initial startup timer delay at `t = 12.3 s`.

---

## Tier 3 — Real macOS Tahoe Measurements (RTX 5060 Ti, Local R&D `v0.8.3` / `v0.8.4` / `v0.8.4.1`)

| Build | Active Playback Duration | DirectSound Config | `gap=1` Underruns | `least_us` Margin | `audio_timer_delayed` Max | Real-macOS User Listening Feedback |
|---|---|---|---|---|---|---|
| `v0.8.3` (baseline) | `159.1 min` | `185.76 ms` ring / `60 ms` reserve / `s16` | **`210`** (~1.32/min) | Frequent collapses | — | Frequent random pops |
| `v0.8.4` | `11.3 min` | `400 ms` ring / `120 ms` reserve / `100..150 ms` keep / `s16` + `AboveNormal` | **`0`** | `94.2–110.7 ms` | — | Pop count & amplitude noticeably reduced; occasional pops remain |
| `v0.8.4.1` | `19.6 min` | `400 ms` ring / `120 ms` reserve / `f32` native + MMCSS + 4 ms fade-in + smooth trim + `AboveNormal` | **`0`** | `20.1–97.7 ms` (median `90.1 ms`) | `18 ms` (`dsound_errors = 0`) | **Pop count & amplitude significantly reduced; occasional subtle pops still remain** |

Additional real macOS checks verified on local `v0.8.3`–`v0.8.4.1` (RTX 5060 Ti, `2560×1600 @ 120Hz`):
- Global Transparent Proxy (`svnet_tproxy`): transparent TCP/UDP/DNS routing, fail-closed blocking on proxy disconnect, uninterrupted `10.0.2.2` host services.
- `svguest-agent.pl v0.2.3`: eliminated `/usr/bin/top` XNU `_phys_attribute_test` kernel panics.
- Earlier clean public `v0.8.2-alpha.2` rebuild passed 12/19 real macOS interactive acceptance items (`4m 52s`, `exit=0`, peak `120.2 FPS`, `PCIe Replay = 0`, `0` Device Lost).

---

## Tier 4 — Explicitly Unverified / Open Items

- **Residual occasional subtle audio pops** on real macOS (still open — not claimed resolved).
- **Clean-folder `v0.8.4.1-alpha.1` multi-hour real-macOS soak** (pending user validation after release).
- **Logic Pro compatibility, CoreMIDI / USB MIDI / USB Audio passthrough, and non-RTX 5060 Ti GPUs**.
