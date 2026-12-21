# SVMetal

**GPU-Accelerated macOS Virtualization Stack & Native Windows Desktop Manager (QEMU + WHPX + Reims vGPU + Metal2Vulkan + NVIDIA Vulkan)**

[![CI](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml/badge.svg)](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml)
[![Release Stage](https://img.shields.io/badge/Status-Alpha%20%2F%20Pre--Release-yellow)](docs/VERIFICATION-EVIDENCE.md)
[![Core Version](https://img.shields.io/badge/SVMetal_Core-v0.8.2--alpha.2-blue)](core/UPSTREAM-VERSIONS.json)
[![Manager Version](https://img.shields.io/badge/SVMetal_Manager-v0.2.4-brightgreen)](manager/README.md)
[![Manager License](https://img.shields.io/badge/Manager_License-MIT-green)](manager/LICENSE)
[![Patches License](https://img.shields.io/badge/Core_Patches-GPL--2.0--or--later%20OR%20LGPL--3.0--or--later-orange)](core/patches/LICENSE)

[English](README.md) | [简体中文](README.zh-CN.md) | [Install & Build](docs/INSTALL-AND-BUILD.md) | [Compatibility](docs/COMPATIBILITY.md) | [FAQ & Troubleshooting](docs/FAQ-AND-TROUBLESHOOTING.md)

> **Important Alpha & Legal Notice:**
> - **Not a turnkey macOS VM package**: This Alpha release provides the SVMetal Manager, Core orchestration scripts, minimal upstream source patches, and guest enhancement Tools ISO. You must supply or build upstream `qemu-reims-vgpu`, OVMF/OpenCore firmware, and your own licensed macOS installation.
> - **No Apple assets distributed**: SVMetal **does NOT** provide, host, or bundle macOS installer images, virtual disks, OpenCore/OVMF binaries, or Apple SMC keys. See [LEGAL-MACOS.md](LEGAL-MACOS.md).

---

## 1. What Is SVMetal?

**SVMetal** is **one project with two coordinated products** (plus built-in macOS Guest Enhancement tools as an internal component), built on top of the open-source [Reims vGPU](https://github.com/steelbrain/reims-vgpu), [Metal2Vulkan](https://github.com/steelbrain/metal2vulkan), and [qemu-reims-vgpu](https://github.com/steelbrain/qemu-reims-vgpu) stack for Windows 11 (WHPX + NVIDIA Vulkan):

1. **SVMetal Core (`core/`, v0.8.2)**
   - Pinned upstream commits + minimal, reproducible source patches (`120 Hz` display & `MAILBOX` swapchain telemetry, `Window`/`Swapchain` decoupling, `2560×1600` & `2560×1440` HiDPI presets).
   - **Hardened Windows 11 stability & safety architecture**:
     - Medium-Integrity (`S-1-16-8192`) VM execution paired with an independent elevated hardware guard (`Watch-NVIDIA.ps1` / `Ti.ps1`).
     - Per-process NVIDIA Vulkan ICD isolation (`VK_DRIVER_FILES`) and explicit GPU UUID locking (`core/config/gpu.json`).
     - **Modern Standby (S0ix) host power guard** (`power_guard.py` using Win32 `PowerCreateRequest` + `PowerRequestExecutionRequired`) that prevents unexpected host sleep during long sessions while still allowing screen-off and lock screen.
     - **Incremental Windows Event Log monitoring** (`EventRecordID > cursor`, ~47–95 ms constant cost) + **15s monotonic heartbeat** + live Win32 PID verification + **25s Graceful ACPI shutdown** for non-hardware monitor faults vs immediate **Emergency QMP Halt** for real hardware faults (`WATCHDOG`, `nvlddmkm`, `WHEA`, `ERROR_DEVICE_LOST`, PCIe replay).
   - Host loopback services: DirectSound silence-avoiding audio parameterization (`>= 120 ms` ring buffer), bidirectional zero-CLT text clipboard (`SVClip`), host-to-guest drag-and-drop with SHA-256 verification (`SVTransfer`), optional WebDAV share (`SVShare`), and optional RTP-MIDI bridge (`SVMIDI`).
2. **SVMetal Manager (`manager/`, v0.2.4 — MIT Licensed)**
   - Native Windows **C# WPF (.NET Framework 4.8)** desktop management application (13 navigation pages, Dark/Light themes, 175% DPI aware, system tray integration).
   - Built-in **Unified macOS Guest Enhancement Hub** (`manager/guest-agent/` + reproducible read-only companion Tools ISO) featuring token authentication (`127.0.0.1:18095`), strict command whitelisting (no arbitrary shell execution), graphical Finder `.app` one-click install, and real-time macOS telemetry.
   - Unified decoupled daily disk pool management (upgrade Core versions without copying 50+ GB `.qcow2` disks).

---

## 2. Architecture Overview

```text
+-------------------------------------------------------------------+
|  SVMetal Manager v0.2.4 (C# WPF .NET 4.8 · MIT · Medium IL)       |
|  13-Page GUI · Live Telemetry · Log Center · Security Audit       |
|  Guest Enhancement Hub (127.0.0.1:18095, Token + Whitelist)       |
+-------------------------------+-----------------------------------+
                                | spawns / monitors / QMP / JSON
+-------------------------------v-----------------------------------+
|  SVMetal Core v0.8.2 (Orchestration · MIT + Upstream Patches)     |
|  +---------------------------+  +-------------------------------+ |
|  | Standard-NVIDIA / watch.py|  | Watch-NVIDIA.ps1 (Admin UAC)  | |
|  | Medium Integrity Token    |  | Incremental EventRecordID     | |
|  | Modern Standby PowerGuard |  | NVML Temp/Power/PCIe Replay   | |
|  | Monotonic 15s Guard + ACPI|  | WATCHDOG .dmp Watcher         | |
|  +-------------+-------------+  +---------------+---------------+ |
|                |                                |                 |
|  +-------------v--------------------------------v---------------+ |
|  | QEMU + WHPX + Reims vGPU + Metal2Vulkan + NVIDIA Vulkan ICD  | |
|  | Loopback Services: SVClip · SVTransfer · SVShare · SVMIDI    | |
|  +-----------------------------+--------------------------------+ |
+--------------------------------|----------------------------------+
                                 | virtio-net / virtio-snd / serial
+--------------------------------v----------------------------------+
|  macOS Guest (User-Supplied, Licensed Installation)               |
|  Metal 3 · AppleVirtIOSound · Unified Perl Guest Agent (Zero-CLT) |
+-------------------------------------------------------------------+
```

### SVMetal Manager Screenshots (v0.2.4 · Sanitized)

| Overview & Lifecycle Control | Unified Guest Enhancements | Live Multi-Layer Telemetry |
|---|---|---|
| ![SVMetal Manager Overview](docs/images/manager-overview.png) | ![SVMetal Manager Guest Enhancements](docs/images/manager-guest-enhancements.png) | ![SVMetal Manager Monitor](docs/images/manager-monitor.png) |

---

## 3. Honest Verification Status (CI vs. Simulation vs. Real GPU vs. Real macOS)

SVMetal strictly separates **GitHub Actions CI checks**, **host/simulation tests**, **real GPU firmware/host tests**, and **real macOS interactive acceptance**:

| Area | GitHub Actions CI (No GPU) | Host / Simulation | Real macOS Guest | Notes |
|---|---|---|---|---|
| **Static Lint, Privacy Scan, PS 5.1 BOM, Upstream Patch Stack (`0001`–`0003`)** | **PASS** | **PASS** | N/A | Automated on every PR via `windows-latest` (`ci.yml` + `scripts/Audit-PublicRelease.py`). |
| **Manager Build, Loopback Auth, OTA Bundle, PID Identity & OSK Redaction** | **PASS** (`--hub-self-test`) | **PASS** | **PASS** (R&D v0.2.4) | Verified session identity (`active-session.json` + Win32 `GetProcessTimes`), full 8-file guest bundle, and scrubbed logs. |
| **Core Stability Guards** (Modern Standby, Incremental Events, 15s Monotonic, PID Reuse, Atomic Disk Lock, Fingerprint Invalidation) | **12/12 PASS** | **12/12 PASS** | **PASS on Live R&D v0.8.2 (2.14+ Hours)** | Live R&D Core `v0.8.2` (`2560×1600 @ 120Hz`, RTX 5060 Ti) ran **2 h 08 min (`7,700 s`)**: 7,221 NVML samples, max `52°C`, max `37.49 W`, `PCIe Replay = 0`, `0` Device Lost, `dsound_errors = 0`, 29 transient `5.0–5.2s` wake delays survived. *Public `alpha.2` clean rebuild has NOT yet been run in a separate real macOS boot test.* |
| **Display & Scaling** (`720p`/`1080p`/`1440p`/`1600p`, windowed/fullscreen, mouse, 175% DPI) | Patch stack check only | PASS | **PASS** (RTX 5060 Ti) | Peak measured `120.7 FPS` guest new / `120.6 FPS` host unique (`MAILBOX`) on `2560×1600 @ 120Hz`; sustained FPS depends on workload & PCIe/TB4 bandwidth. |
| **Audio Output** (VirtIO Sound + DirectSound `>= 120ms` ring buffer) | Syntax / param checks | PASS | **PASS** | Stereo 48 kHz system alerts & YouTube verified; microphone disabled by default to prevent Bluetooth HFP fallback. |
| **Networking, Bidirectional Clipboard (`SVClip`) & Drag-and-Drop (`SVTransfer`)** | **PASS** (`test_svtransfer_e2e.py --ci`, Perl/Bash lint, Tools ISO verify) | **PASS** | **PASS** (Core v0.7.9.1+) | Text UTF-8/Emoji clipboard + single/multi-file/folder drag-drop with SHA-256 verified. |
| **CoreMIDI / Low-Latency Audio / Logic Pro Compatibility** | Not tested | Host loopback only | **NOT YET VERIFIED** | **Alpha / Pre-Release — Do NOT assume Logic Pro compatibility or pro low-latency audio yet.** |

See [docs/VERIFICATION-EVIDENCE.md](docs/VERIFICATION-EVIDENCE.md) and [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md) for complete details.

---

## 4. Hardware & Software Requirements

- **OS**: Windows 11 (x64) with **Windows Hypervisor Platform (WHPX)** enabled.
- **CPU**: Modern x86_64 CPU with hardware virtualization (tested on AMD Ryzen AI Max+ 395, 8 vCPUs assigned).
- **RAM**: >= 32 GB host RAM (64 GB+ recommended for 32 GiB VM profile). Memory preflight dynamically scales from configured VM RAM (`VmGiB + 10 GiB` free physical RAM and `VmGiB + 12 GiB` available commit — e.g., `26/28 GiB` for a 16 GiB VM, `42/44 GiB` for a 32 GiB VM).
- **GPU**: **NVIDIA Vulkan-capable GPU** (verified on **NVIDIA GeForce RTX 5060 Ti**, PCI `10DE:2D04`, via Thunderbolt 4 eGPU).
  - *Known Hardware Limitation*: **AMD Radeon 8060S** (RDNA 3.5 integrated GPU) exhibits repeated Windows `WATCHDOG 0x141` / `VK_ERROR_DEVICE_LOST` crashes (tracked upstream in `steelbrain/reims-vgpu#309`). Software rendering (Lavapipe) is usable only for emergency recovery.
- **Build Tools (Fresh Machine)**:
  - Git for Windows
  - Python 3.10+ (stdlib only — zero pip packages required)
  - Visual Studio 2022 / Build Tools (for Roslyn `csc.exe`, targeting Windows built-in .NET Framework 4.8)
  - Rust toolchain (`rustup`, matching `reims-vgpu`'s `rust-version`) + MSYS2 (for building upstream `reims_vgpu_c.dll` and `qemu-reims-vgpu`)

---

## 5. Quick Start (Fresh Windows 11 Machine)

Full instructions: [docs/INSTALL-AND-BUILD.md](docs/INSTALL-AND-BUILD.md)

```powershell
# 1. Clone repository
git clone https://github.com/zyk262/SVMetal.git
cd SVMetal

# 2. Check Windows environment, WHPX, NVIDIA GPUs, RAM, and build dependencies
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CheckOnly

# 3. One-stop build & local setup (builds Manager v0.2.4, Tools ISO, interactive GPU UUID selection & configs)
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CreateShortcuts

# 4. (Optional) Fetch pinned upstream Reims vGPU / Metal2Vulkan, apply clean patches, and build reims_vgpu_c.dll
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1

# 5. Run Core stability & safety regression suite (no macOS VM booted)
python -X utf8 .\core\tests\test_v082_stability_guard.py
```

---

## 6. Known Issues & Limitations

- **No Prebuilt QEMU / MSYS2 Bundle**: To strictly comply with GPL-2.0 / LGPL-3.0 Complete Corresponding Source obligations across ~85 MSYS2 DLLs, SVMetal distributes reproducible build scripts and minimal source patches rather than bundling third-party QEMU binaries.
- **AMD Radeon 8060S Device Lost**: Not supported as a rendering backend due to Windows `WATCHDOG 0x141` resets (`reims-vgpu#309`).
- **DirectSound Buffer Floor**: `qemu-reims-vgpu`'s DirectSound backend silences (`free=0`) when `out.buffer-length` is below ~100 ms (`reims-vgpu#308`); SVMetal automatically enforces `>= 120 ms` ring buffers (`128 ms` in balanced mode). Professional ultra-low-latency audio (WASAPI exclusive) is not yet implemented.
- **Logic Pro Untested**: Logic Pro installation, CoreMIDI latency, and multi-track DAW stability have not yet been verified on real macOS.

---

## 7. AI-Assisted Development Disclosure

SVMetal was developed with **AI-assisted engineering** (human-directed architecture, hardware acceptance, safety boundaries, and manual real-macOS verification, with coding/refactoring/test-automation assistance from AI coding agents). Every automated check, compilation, and hardware test reported in this repository was executed on real local hardware and verified against raw logs. Upstream contributions strictly follow each upstream project's AI policy (for example, no AI-generated C patches are submitted to `qemu-reims-vgpu`).

## 8. Upstream Acknowledgments & Licensing

SVMetal stands on the shoulders of:
- **[Reims vGPU](https://github.com/steelbrain/reims-vgpu)** (`GPL-2.0-or-later OR LGPL-3.0-or-later`)
- **[Metal2Vulkan](https://github.com/steelbrain/metal2vulkan)** (`GPL-2.0-or-later OR LGPL-3.0-or-later`)
- **[QEMU (`qemu-reims-vgpu`)](https://github.com/steelbrain/qemu-reims-vgpu)** (`GPL-2.0-only`)
- **[SDL3](https://github.com/libsdl-org/SDL)** (`Zlib`), **[OpenCore](https://github.com/acidanthera/OpenCorePkg)** (`BSD-3-Clause`), and **[OVMF / EDK II](https://github.com/tianocore/edk2)** (`BSD-2-Clause-Patent`)

We actively contribute general-purpose fixes and hardware findings back upstream (including `metal2vulkan#109`, `#110`, `reims-vgpu#308`, `#309`, `#310`, and `#252`).

- **SVMetal Manager & Original SVMetal Code**: [MIT License](LICENSE)
- **Upstream Source Patches (`core/patches/`)**: [GPL-2.0-or-later OR LGPL-3.0-or-later](core/patches/LICENSE)
- **Full Attributions & Obligations**: [NOTICE](NOTICE) · [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) · [LEGAL-MACOS.md](LEGAL-MACOS.md)
