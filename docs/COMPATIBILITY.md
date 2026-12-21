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

## 2. Functional Matrix (Public `v0.8.2-alpha.2` Clean Rebuild + Manager `v0.2.4`)

| Feature | Public `v0.8.2-alpha.2` Status | Details |
|---|---|---|
| Manager Launch & macOS Desktop Boot | **Verified** | Clean public rebuild (`reims_vgpu_c.dll` + `SVMetalManager.exe` + `svmetal-tools-v082.iso`) booted real macOS desktop cleanly (`exit=0`). |
| macOS System Information "Metal 3" Label Check | **Unverified on `alpha.2`** | `qemu.log` confirmed `72,757` Metal-to-Vulkan completion handlers executed on RTX 5060 Ti, but explicit macOS System Information UI check was not performed in this session. |
| `2560×1600 @ 120 Hz` Display Mode (`MAILBOX`) | **Verified (Peak `120.2 FPS`)** | Declared `120 Hz`, `2560×1600` scanout, peak `120.2 FPS` guest new / host unique measured; sustained FPS depends on workload. |
| Window Resize / Fullscreen / Scaling / 175% DPI | **Verified** | Decoupled swapchain resize (`2288×1432` -> `1276×1462`), fullscreen toggle, and scaling verified on real macOS. |
| Audio Output (VirtIO Sound + DirectSound) | **Verified** | Stable stereo 48 kHz output (`35,664 B` ring buffer, `51` placements, `dsound_gaps = 0`, `dsound_errors = 0`). |
| Audio Input / Microphone | **Disabled by Default** | Intentionally off by default to prevent Windows Bluetooth HFP quality collapse. |
| QEMU User-Mode NAT Networking + Optional Local Proxy | **Verified** | DHCP, DNS, HTTPS, and local host proxy verified with zero host firewall changes. |
| Bidirectional Text Clipboard (`SVClip`, Zero-CLT) | **Verified** | Confirmed both `win->mac` and `mac->win` text sync with zero plaintext logged. |
| Windows → macOS Drag-and-Drop (`SVTransfer`) | **Verified** | Single file, multi-file, and folder drag-and-drop verified on real macOS. |
| Manager Live Performance Monitoring | **Verified** | Live GPU/host telemetry verified during real macOS session (`297` NVML samples, `28–38°C`, `PCIe Replay = 0`). |
| Lock Screen / Display-Off Survival & Clean Guest Shutdown | **Verified** | Modern Standby `PowerGuard` active during run and cleanly released; guest exited via clean `SHUTDOWN (guest-shutdown)`. |
| Unified Guest Agent Connection & OTA Update | **Unverified on `alpha.2`** | Hub self-test passes in CI and locally; live macOS Guest Agent pairing & OTA update were not exercised in the `alpha.2` session. |
| 30 min / 60 min / 120 min Soak, Long-Run Zero-Drop & Reboot Persistence | **Unverified on `alpha.2`** | Clean public `alpha.2` session ran `4m 52s` (`291.86 s`); multi-hour soak & post-shutdown reboot remain unverified on `alpha.2`. *(Earlier internal R&D `v0.8.2` soak of 2h 08m is NOT attributed to `alpha.2`.)* |
| WebDAV Shared Folder (`SVShare`) | **Host Tested / Guest Unverified** | Optional, disabled by default. |
| CoreMIDI / USB MIDI / USB Audio Passthrough | **Host Tested / Guest Unverified** | Whitelist-protected; not yet verified on real macOS. |
| **Logic Pro & Multi-Track Music Production** | **NOT YET VERIFIED** | **Do not treat desktop/audio verification as Logic Pro compatibility.** Dedicated DAW & low-latency audio work is planned for Core `v0.9.0` + Manager `v0.3.0`. |
