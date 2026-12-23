# SVMetal

**GPU-Accelerated macOS Virtualization Stack & Native Windows Desktop Manager (QEMU + WHPX + Reims vGPU + Metal2Vulkan + NVIDIA Vulkan)**

[![CI](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml/badge.svg)](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml)
[![Release Stage](https://img.shields.io/badge/Status-Alpha%20%2F%20Pre--Release-yellow)](docs/VERIFICATION-EVIDENCE.md)
[![Core Version](https://img.shields.io/badge/SVMetal_Core-v0.8.4.1--alpha.1-blue)](core/UPSTREAM-VERSIONS.json)
[![Manager Version](https://img.shields.io/badge/SVMetal_Manager-v0.2.6-brightgreen)](manager/README.md)
[![Manager License](https://img.shields.io/badge/Manager_License-MIT-green)](manager/LICENSE)
[![Patches License](https://img.shields.io/badge/Core_Patches-GPL--2.0%20%2F%20LGPL--3.0-orange)](THIRD_PARTY_LICENSES.md)

[English](README.md) | [简体中文](README.zh-CN.md) | [Changelog](CHANGELOG.md) | [Install & Build](docs/INSTALL-AND-BUILD.md) | [Compatibility](docs/COMPATIBILITY.md) | [FAQ & Troubleshooting](docs/FAQ-AND-TROUBLESHOOTING.md)

> **Important Alpha & Legal Notice:**
> - **Not a turnkey macOS VM package**: This Alpha release provides SVMetal Manager, Core orchestration scripts, the Go transparent proxy gateway (`svnet_tproxy`), minimal upstream source patches (`reims-vgpu`, `metal2vulkan`, `qemu-reims-vgpu`), and the read-only macOS Tools ISO. You must supply or build upstream `qemu-reims-vgpu`, OVMF/OpenCore firmware, and your own licensed macOS installation.
> - **No Apple assets distributed**: SVMetal **does NOT** provide, host, or bundle macOS installer images, virtual disks, OpenCore/OVMF binaries, or Apple SMC keys. See [LEGAL-MACOS.md](LEGAL-MACOS.md).
> - **Local QEMU Patches Notice**: Patches `core/patches/qemu-reims-vgpu/0002..0003` are maintained locally by SVMetal for reproducible DirectSound stability builds and have **NOT** been submitted or accepted upstream (in compliance with QEMU's `docs/devel/code-provenance.rst`).

---

## 1. What Is SVMetal?

**SVMetal** is **one project with two coordinated products** (plus built-in macOS Guest Enhancement tools as an internal component), built on top of the open-source [Reims vGPU](https://github.com/steelbrain/reims-vgpu), [Metal2Vulkan](https://github.com/steelbrain/metal2vulkan), and [qemu-reims-vgpu](https://github.com/steelbrain/qemu-reims-vgpu) stack for Windows 11 (WHPX + NVIDIA Vulkan):

1. **SVMetal Core (`core/`, v0.8.4.1)**
   - Pinned upstream commits + reproducible sequential source patch stacks (`reims-vgpu`, `metal2vulkan`, and `qemu-reims-vgpu` audio fixes).
   - **Audio Stability (`studio` profile, v0.8.4 + v0.8.4.1)**:
     - 400 ms DirectSound ring buffer + 120 ms reserve + 100..150 ms smooth trim floor + Windows **MMCSS (`Pro Audio`)** thread priority + native **32-bit IEEE float (`f32`)** output (with automatic `s16` fallback) + **4 ms recovery fade-in** + automatic host endpoint sample-rate matching + `AboveNormal` QEMU priority.
     - *Honest status*: Real macOS testing showed pop frequency and amplitude dropped substantially (`gap=1`: `210` over 159.1 min in v0.8.3 → `0` over 11.3 min in v0.8.4 and `0` over 19.6 min in v0.8.4.1), **but occasional subtle audio pops still remain**.
   - **Global Transparent Proxy Gateway (`svnet_tproxy`, v0.8.3)**:
     - Reproducible Go user-space L2/L3 gateway (`core/services/netproxy/`, gVisor netstack) over QEMU `-netdev socket`.
     - Transparently routes all external guest TCP, UDP/QUIC, and DNS traffic through the host's local SOCKS5 proxy (v2rayN / Clash Verge Rev / Clash) with **fail-closed** disconnect protection and preserved `10.0.2.2` host local communication.
   - **Hardened Windows 11 Stability & Safety Architecture**:
     - Medium-Integrity (`S-1-16-8192`) VM execution paired with an independent elevated hardware guard (`Watch-NVIDIA.ps1` / `Ti.ps1`).
     - Per-process NVIDIA Vulkan ICD isolation (`VK_DRIVER_FILES`) and explicit GPU UUID locking (`core/config/gpu.json`).
     - Non-blocking popup alert for high GPU power draw (5-minute cooldown), while strictly preserving hard `STOP.txt` protection for thermal (`>= max_temp_c`), PCIe replay, `WATCHDOG` dumps, and `nvlddmkm` / `WHEA` faults.
     - Modern Standby (S0ix) host power guard (`power_guard.py`), incremental Windows Event Log polling (`EventRecordID > cursor`), 15s monotonic heartbeat, live Win32 PID verification, and 25s Graceful ACPI shutdown for non-hardware monitor faults.
   - Host loopback services: zero-CLT bidirectional text clipboard (`SVClip`), host-to-guest drag-and-drop with SHA-256 verification (`SVTransfer`), optional WebDAV share (`SVShare`), and optional RTP-MIDI bridge (`SVMIDI`).
2. **SVMetal Manager (`manager/`, v0.2.6 — MIT Licensed)**
   - Native Windows **C# WPF (.NET Framework 4.8)** desktop management application (13 navigation pages, Dark/Light themes, 175% DPI aware, system tray integration).
   - Built-in Global Transparent Proxy toggle & live status monitor (**Network**), Microphone Input toggle & CoreAudio capture meter (**Audio Diagnostics**), `netproxy.log` viewer (**Log Center**), and Studio audio profile/format/priority controls (**Config**).
   - Built-in **Unified macOS Guest Enhancement Hub** (`manager/guest-agent/` + reproducible read-only companion Tools ISO `svmetal-tools-v0841.iso`), including **`svguest-agent.pl v0.2.3`** (replaces `/usr/bin/top` with `/bin/ps` to eliminate macOS XNU `_phys_attribute_test` kernel panics under WHPX).

---

## 2. Architecture Overview

```text
+-------------------------------------------------------------------+
|  SVMetal Manager v0.2.6 (C# WPF .NET 4.8 · MIT · Medium IL)       |
|  13-Page GUI · Live Telemetry · Global Proxy · Mic Control        |
|  Guest Enhancement Hub (127.0.0.1:18095, Token + Whitelist)       |
+-------------------------------+-----------------------------------+
                                | spawns / monitors / QMP / JSON
+-------------------------------v-----------------------------------+
|  SVMetal Core v0.8.4.1 (Orchestration · MIT + Upstream Patches)   |
|  +---------------------------+  +-------------------------------+ |
|  | Standard-NVIDIA / watch.py|  | Watch-NVIDIA.ps1 (Admin UAC)  | |
|  | Medium Integrity Token    |  | Incremental EventRecordID     | |
|  | Modern Standby PowerGuard |  | NVML Temp/PCIe Hard-Stop      | |
|  | Monotonic 15s Guard + ACPI|  | Power-Warn Popup (No Lock)    | |
|  +-------------+-------------+  +---------------+---------------+ |
|                |                                |                 |
|  +-------------v--------------------------------v---------------+ |
|  | QEMU (Audio 0001..0003) + WHPX + Reims vGPU + Metal2Vulkan   | |
|  | NVIDIA Vulkan ICD · svnet_tproxy (Go gVisor) · DirectSound   | |
|  | Loopback Services: SVClip · SVTransfer · SVShare · SVMIDI    | |
|  +-----------------------------+--------------------------------+ |
+--------------------------------|----------------------------------+
                                 | virtio-net / virtio-snd / serial
+--------------------------------v----------------------------------+
|  macOS Guest (User-Supplied, Licensed Installation)               |
|  Metal 3 · AppleVirtIOSound · svguest-agent.pl v0.2.3 (Zero-CLT)  |
+-------------------------------------------------------------------+
```

### SVMetal Manager Screenshots (Sanitized)

| Overview & Lifecycle Control | Unified Guest Enhancements | Live Multi-Layer Telemetry |
|---|---|---|
| ![SVMetal Manager Overview](docs/images/manager-overview.png) | ![SVMetal Manager Guest Enhancements](docs/images/manager-guest-enhancements.png) | ![SVMetal Manager Monitor](docs/images/manager-monitor.png) |

---

## 3. Honest Verification Status (CI vs. Host/Simulation vs. Real macOS)

SVMetal strictly separates **GitHub Actions CI checks**, **host/simulation tests**, **real macOS R&D verification**, and **clean public rebuild verification**:

| Area | GitHub Actions CI (No GPU) | Host / Simulation | Real macOS Verification (RTX 5060 Ti) | Notes |
|---|---|---|---|---|
| **Static Lint, Privacy Scan, PS 5.1 BOM, All 3 Upstream Patch Stacks & Core/Manager/Go Builds** | **PASS** | **PASS** | — | Sequentially verifies `reims-vgpu`, `metal2vulkan`, and `qemu-reims-vgpu` (`0001..0003`) patches, builds `reims_vgpu_c.dll`, `svnet_tproxy.exe`, `SVMetalManager.exe v0.2.6`, and `svmetal-tools-v0841.iso`. |
| **Audio Stability (`studio` / `f32` / MMCSS / 4 ms fade / auto sample-rate)** | Unit tests (`test_v0841_audio_and_guard.py`) | **PASS** (30-min WASAPI loopback stress in v0.8.4; 22/22 C unit tests in v0.8.4.1) | **Improved — Residual Occasional Subtle Pops** | Local R&D `v0.8.4.1` real macOS session (`19.6 min`): `dsound_gaps = 0`, `f32` native, `audio_timer_delayed` max `18 ms`; user confirmed pop frequency & amplitude dropped significantly, **but occasional subtle pops still occur**. Not yet claimed zero-pop. |
| **Global Transparent Proxy (`svnet_tproxy`, TCP/UDP/DNS, Fail-Closed)** | **PASS** (`go test` E2E mock) | **PASS** | **PASS** (local R&D v0.8.3–v0.8.4.1) | Verified transparent TCP/UDP/DNS routing, fail-closed blocking on proxy disconnect, and uninterrupted `10.0.2.2` host services. |
| **Guest Agent `v0.2.3` (`ps` replacing `top`)** | **PASS** (`perl -c` + `--self-test`) | **PASS** (`--hub-self-test`) | **PASS** (local R&D v0.8.3–v0.8.4.1) | Eliminated macOS Tahoe XNU `_phys_attribute_test` kernel panics triggered by `/usr/bin/top`. |
| **Display (`2560×1600 @ 120Hz`), Clipboard, Drag-and-Drop, NAT, Lock-Screen Survival & Clean Shutdown** | **PASS** (`test_v082_stability_guard.py`, `test_v083_watch_display_regex.py`, `test_svtransfer_e2e.py`) | **PASS** | **PASS** (verified on `v0.8.2-alpha.2` clean rebuild & local R&D `v0.8.4.1`) | Public `v0.8.4.1-alpha.1` clean-folder real-macOS soak & multi-hour endurance remain **pending user validation**. |
| **CoreMIDI / Ultra-Low-Latency Audio / Logic Pro Compatibility** | Not tested | Host loopback only | **NOT YET VERIFIED** | **Alpha / Pre-Release — Do NOT assume Logic Pro compatibility yet.** |

See [docs/VERIFICATION-EVIDENCE.md](docs/VERIFICATION-EVIDENCE.md), [docs/COMPATIBILITY.md](docs/COMPATIBILITY.md), and [docs/RELEASE-NOTES-v0.8.4.1-alpha.1.md](docs/RELEASE-NOTES-v0.8.4.1-alpha.1.md) for full evidence.

---

## 4. Hardware & Software Requirements

- **OS**: Windows 11 (x64) with **Windows Hypervisor Platform (WHPX)** enabled.
- **CPU**: Modern x86_64 CPU with hardware virtualization (tested on AMD Ryzen AI Max+ 395, 8 vCPUs assigned).
- **RAM**: >= 32 GB host RAM (64 GB+ recommended for 32 GiB VM profile). Memory preflight dynamically scales from configured VM RAM (`VmGiB + 10 GiB` free physical RAM and `VmGiB + 12 GiB` available commit).
- **GPU**: **NVIDIA Vulkan-capable GPU** (verified on **NVIDIA GeForce RTX 5060 Ti**, PCI `10DE:2D04`, via Thunderbolt 4 eGPU).
  - *Known Hardware Limitation*: **AMD Radeon 8060S** (RDNA 3.5 iGPU) exhibits repeated Windows `WATCHDOG 0x141` / `VK_ERROR_DEVICE_LOST` crashes (`steelbrain/reims-vgpu#309`).
- **Build Tools (Fresh Machine)**:
  - Git for Windows, Python 3.10+ (stdlib only)
  - Visual Studio 2022 / Build Tools (Roslyn `csc.exe`, .NET Framework 4.8)
  - Go 1.23+ (optional: to build `svnet_tproxy.exe` from source; prebuilt binary also included in the Core release archive)
  - Rust (`rustup`) + MSYS2 MINGW64 (to build `reims_vgpu_c.dll` and patched `qemu-system-x86_64.exe` from pinned upstream commits)

---

## 5. Quick Start (Fresh Windows 11 Machine)

Full instructions: [docs/INSTALL-AND-BUILD.md](docs/INSTALL-AND-BUILD.md)

```powershell
# 1. Clone repository
git clone https://github.com/zyk262/SVMetal.git
cd SVMetal

# 2. Check Windows environment, WHPX, NVIDIA GPUs, RAM, and build dependencies
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CheckOnly

# 3. One-stop build & local setup (builds Manager v0.2.6, Tools ISO v0841, svnet_tproxy.exe if Go installed, GPU UUID config)
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CreateShortcuts

# 4. Fetch pinned upstream Reims vGPU / Metal2Vulkan / QEMU, verify & apply patch stacks, and build reims_vgpu_c.dll
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1

# 5. (In MSYS2 MINGW64) Build patched qemu-system-x86_64.exe with DirectSound studio/f32/MMCSS audio stack
#    bash core/scripts/Build-QemuAudio.sh --reims-lib-dir <path-to-reims-release>

# 6. Run Core automated regression suites (no macOS VM booted)
python -X utf8 .\core\tests\test_v082_stability_guard.py
python -X utf8 .\core\tests\test_v083_watch_display_regex.py
python -X utf8 .\core\tests\test_v0841_audio_and_guard.py
```

---

## 6. Known Issues & Limitations

- **Residual Occasional Audio Pops**: Core `v0.8.4.1` substantially reduced both pop count and amplitude on real macOS, **but occasional subtle pops still occur** and remain under investigation.
- **No Prebuilt QEMU / MSYS2 Bundle**: To strictly comply with GPL-2.0 / LGPL-3.0 Complete Corresponding Source obligations across ~85 MSYS2 DLLs, SVMetal distributes reproducible source patches (`core/patches/qemu-reims-vgpu/`) and build scripts (`core/scripts/Build-QemuAudio.sh`) rather than bundling `qemu-system-x86_64.exe`.
- **AMD Radeon 8060S Device Lost**: Not supported due to Windows `WATCHDOG 0x141` resets (`reims-vgpu#309`).
- **Logic Pro Untested**: Logic Pro installation, CoreMIDI latency, and multi-track DAW workflows have not yet been verified on real macOS.

---

## 7. AI-Assisted Development Disclosure

SVMetal was developed with **AI-assisted engineering** (human-directed architecture, hardware acceptance, safety boundaries, and manual real-macOS verification, with coding/refactoring/test-automation assistance from AI coding agents). Upstream contributions strictly follow each upstream project's AI policy: no AI-generated C patches are submitted to `qemu-reims-vgpu`; only empirical telemetry reports and technical suggestions have been shared in `steelbrain/reims-vgpu` (`#308`, `#222`, `#338`).

## 8. Upstream Acknowledgments & Licensing

- **[Reims vGPU](https://github.com/steelbrain/reims-vgpu)** (`GPL-2.0-or-later OR LGPL-3.0-or-later`)
- **[Metal2Vulkan](https://github.com/steelbrain/metal2vulkan)** (`GPL-2.0-or-later OR LGPL-3.0-or-later`)
- **[QEMU (`qemu-reims-vgpu`)](https://github.com/steelbrain/qemu-reims-vgpu)** (`GPL-2.0-only`; `audio/dsoundaudio.c` MIT)
- **[gVisor netstack](https://github.com/google/gvisor)** (`Apache-2.0`), **[SDL3](https://github.com/libsdl-org/SDL)** (`Zlib`), **[OpenCore](https://github.com/acidanthera/OpenCorePkg)** (`BSD-3-Clause`), and **[OVMF / EDK II](https://github.com/tianocore/edk2)** (`BSD-2-Clause-Patent`)

Upstream community reports & PRs submitted: `metal2vulkan#109`, `#110`, `reims-vgpu#222`, `#252`, `#308`, `#309`, `#310`, and `#338`.

- **SVMetal Manager & Original SVMetal Code**: [MIT License](LICENSE)
- **Upstream Source Patches (`core/patches/`)**: Inherit respective upstream licenses ([THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md))
- **Full Attributions & Legal**: [NOTICE](NOTICE) · [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) · [LEGAL-MACOS.md](LEGAL-MACOS.md)
