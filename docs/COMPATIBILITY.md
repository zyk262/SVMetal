# Compatibility Matrix

> All results below are reported strictly from real measurements on Windows 11 x64 (WHPX). Unverified items are explicitly marked **Not Verified** or **Unsupported**.

## 1. Host GPU Backends

| GPU / Backend | Status | Measured Behavior |
|---|---|---|
| **NVIDIA GeForce RTX 5060 Ti** (`10DE:2D04`, Blackwell, TB4 eGPU) | **Verified Working** | Real macOS Tahoe Metal 3 acceleration, ~7.7 GB guest VRAM, `1280×720` / `1920×1080` / `2560×1600`, peak `120.3 FPS` (`MAILBOX`), `0` Device Lost, `0` new `WATCHDOG`, `PCIe Replay = 0`. |
| **Other NVIDIA RTX (Ampere / Ada / Blackwell)** | **Expected Compatible (Untested)** | Configure via `core/scripts/Configure-Gpu.ps1`. Community test reports welcome. |
| **NVIDIA GeForce RTX 5080 (TB4 eGPU)** | **Paused / Not Recommended Yet** | Observed higher power draw and PCIe replay counter increments during earlier high-load runs; paused pending further tuning. |
| **AMD Radeon 8060S (RDNA 3.5 iGPU)** | **Unsupported (Known Crash)** | Reproduced 4× `VK_ERROR_DEVICE_LOST` / Windows `WATCHDOG 0x141` dumps despite disabling VA-API, locking 720p, and conservative sync (`steelbrain/reims-vgpu#309`). |
| **Lavapipe (Vulkan CPU Software)** | **Emergency Fallback Only** | Can boot to Finder, but severely sluggish; not suitable for daily desktop or audio work. |

## 2. Functional Matrix (Core `v0.8.4.1-alpha.1` + Manager `v0.2.6` + Guest Agent `v0.2.3`)

| Feature | Status | Details |
|---|---|---|
| **Audio Output — `studio` Profile (400 ms ring / 120 ms reserve / `f32` / MMCSS / 4 ms fade-in / auto sample-rate)** | **Significantly Improved (Residual Occasional Subtle Pops)** | Local R&D `v0.8.4.1` real macOS (`19.6 min`): `dsound_gaps = 0` (down from `210` over `159.1 min` in `v0.8.3`), `f32` native, `audio_timer_delayed` max `18 ms`, `dsound_errors = 0`. User confirmed pop frequency and amplitude dropped significantly, **but occasional subtle pops still occur**. |
| **Audio Input / Microphone** | **Supported (Off by Default)** | Toggleable in Manager **Audio Diagnostics** (`音频诊断`) with Windows microphone privacy consent check and live capture meter; kept off by default to avoid Bluetooth HFP stereo downgrade. |
| **Global Transparent Proxy (`svnet_tproxy`, TCP/UDP/QUIC/DNS, Fail-Closed)** | **Verified (R&D Real macOS + CI Go E2E)** | Routes all external guest TCP/UDP/DNS via host SOCKS5 (v2rayN/Clash), blocks external leaks on disconnect, preserves `10.0.2.2` host local services. Disabled by default in fresh public `profile.default.json` so users without a local proxy still have normal NAT out of the box. |
| **Guest Agent `v0.2.3` (`ps` replacing `top`)** | **Verified (R&D Real macOS + CI Perl Self-Test)** | Eliminates macOS Tahoe XNU `_phys_attribute_test` kernel page-fault panics under WHPX. |
| **GPU Power Warning vs. Thermal/PCIe Hard Lock** | **Verified (Unit Test + R&D Host)** | High power draw triggers a non-blocking popup warning (5-min cooldown, logged as `POWER_WARN`); thermal (`>= max_temp_c`), PCIe replay, `WATCHDOG`, and `nvlddmkm`/`WHEA` remain strict `STOP.txt` hard stops. |
| **Display (`2560×1600 @ 120 Hz`, `MAILBOX`, Window/Fullscreen/Resize, 175% DPI)** | **Verified (RTX 5060 Ti)** | Verified on both `v0.8.2-alpha.2` clean public rebuild and local `v0.8.4.1`. |
| **Bidirectional Clipboard (`SVClip`) & Drag-and-Drop (`SVTransfer`)** | **Verified** | Zero-CLT bidirectional clipboard and single/multi-file + folder drag-and-drop verified. |
| **Lock-Screen / Display-Off Survival & Clean Guest Shutdown** | **Verified** | Modern Standby `PowerGuard` (`allow_screen_off_and_lock=true`) + incremental EventRecordID + 15s monotonic heartbeat. |
| **Clean-Folder `v0.8.4.1-alpha.1` Multi-Hour Real macOS Soak** | **Pending User Acceptance** | Public `v0.8.4.1-alpha.1` CI + downloaded-asset verification passes; multi-hour clean-rebuild soak on real macOS is pending. |
| **CoreMIDI / USB MIDI / USB Audio Passthrough** | **Host Tested / Guest Unverified** | Whitelist-protected; not yet verified on real macOS. |
| **Logic Pro & Multi-Track Music Production** | **NOT YET VERIFIED** | **Do not treat desktop or media playback as Logic Pro compatibility.** Dedicated DAW & low-latency audio work is planned for Core `v0.9.0` + Manager `v0.3.0`. |
