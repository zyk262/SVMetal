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

## 2. Functional Matrix (Core v0.8.2 + Manager v0.2.4)

| Feature | Status | Details |
|---|---|---|
| macOS Desktop & Finder (Metal 3) | **Verified** | Smooth desktop navigation at `1920×1080` and `2560×1600`. |
| Window Resize / Maximize / Restore / Minimize / 175% DPI | **Verified** | Decoupled swapchain + mouse coordinate mapping & scroll verified. |
| 120 Hz Display Mode (`MAILBOX`) | **Peak Verified / Long-Run Pending** | Declared `120 Hz`, peak `120.3 FPS` measured; sustained 120 FPS depends on guest redraw load. |
| Audio Output (VirtIO Sound + DirectSound) | **Verified** | Stable stereo 48 kHz output (system alerts, YouTube, A/V sync) via `>= 120 ms` ring buffer fix. |
| Audio Input / Microphone | **Disabled by Default** | Intentionally off by default to prevent Windows Bluetooth HFP quality collapse. |
| QEMU User-Mode NAT Networking + Optional Local Proxy | **Verified** | DHCP, DNS, HTTPS, App Store verified; zero host firewall changes. |
| Bidirectional Text Clipboard (`SVClip`, Zero-CLT) | **Verified** | UTF-8, Chinese/English, Emoji, multi-line text, Win+C/Win+V, loop prevention. |
| Windows → macOS Drag-and-Drop (`SVTransfer`) | **Verified (v0.7.9.1) / Regression Fixed (v0.8.1+)** | Single file, multi-file, recursive folder, Unicode filenames, SHA-256 verification. |
| Unified Guest Agent & Live macOS Telemetry | **Verified** | Finder `.app` one-click install, live CPU/Memory telemetry, clean shutdown. |
| >= 2-Hour Continuous Stability (Core v0.8.2) | **Pending Final Sign-Off** | Host/simulation 8/8 PASS; real macOS >= 2-hour session sign-off in progress. |
| WebDAV Shared Folder (`SVShare`) | **Host Tested / Guest Pending** | Optional, disabled by default. |
| CoreMIDI / USB MIDI / USB Audio Passthrough | **Host Tested / Guest Pending** | Whitelist-protected; not yet verified on real macOS. |
| **Logic Pro & Multi-Track Music Production** | **NOT YET VERIFIED** | **Do not treat Finder/YouTube verification as Logic Pro compatibility.** Dedicated DAW & low-latency audio validation is planned for a future milestone. |
