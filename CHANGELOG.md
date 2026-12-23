# Changelog

All notable public changes to **SVMetal Core** and **SVMetal Manager** are documented in this file.

## [v0.8.4.1-alpha.1] — 2026-12-23 (Core v0.8.4.1 + Manager v0.2.6 + Guest Agent v0.2.3)

Consolidates all improvements from local R&D iterations **v0.8.3**, **v0.8.4**, and **v0.8.4.1** onto the hardened public `v0.8.2-alpha.2` foundation.

### Added
- **Global Transparent Proxy Gateway (`svnet_tproxy`, Core v0.8.3)**:
  - Reproducible Go user-space L2/L3 gateway (`core/services/netproxy/`, gVisor netstack) attached via QEMU `-netdev socket`.
  - Routes all external guest TCP, UDP/QUIC, and DNS traffic through the host's local SOCKS5 proxy (auto-detecting v2rayN `127.0.0.1:10808`, Clash Verge Rev `127.0.0.1:7897`, or Clash `127.0.0.1:7890`, or custom loopback address).
  - **Fail-closed protection**: immediately blocks external traffic when the host proxy disconnects and auto-recovers when the proxy returns, while always preserving `10.0.2.2` host local services (clipboard, drag-and-drop, Guest Hub, WebDAV, MIDI).
  - Built-in Manager UI toggle & live status badge on the **Network** (`网络管理`) page plus `netproxy.log` integration in **Log Center** (`日志中心`).
- **Audio Stability Stack (`Studio` profile, Core v0.8.4 + v0.8.4.1)**:
  - Sequential reproducible QEMU audio patch stack (`core/patches/qemu-reims-vgpu/0001..0003`) + MSYS2 build script (`core/scripts/Build-QemuAudio.sh`):
    - `0001`: upstream `qemu-reims-vgpu` audio fixes (`992d4da2..1973cecf`, fixing `#308` short-buffer deadlock & upgrading Sinc resampling).
    - `0002` (local, not upstreamed): `studio` 400 ms DirectSound ring headroom + 120 ms reserve + 100..150 ms trim floor.
    - `0003` (local, not upstreamed): Windows **MMCSS (`Pro Audio`)** thread boost, native **32-bit IEEE float (`f32`)** output with automatic `s16` fallback, **4 ms cosine fade-in** on recovery, and smooth clock trim.
  - Automatic host default audio endpoint sample-rate matching (`audio_auto_sample_rate: true`, queries Windows CoreAudio COM mix format instead of hardcoding a global sample rate).
  - `AboveNormal` QEMU process priority option (`qemu_priority: "above_normal"`) and `audio_timer_delayed` telemetry tracking.
- **Audio Input / Microphone Control (Manager v0.2.6)**:
  - Independent microphone toggle, Windows microphone privacy consent check, default capture endpoint meter, and live QEMU capture session indicator on the **Audio Diagnostics** (`音频诊断`) page.
- **GPU High-Power Notification Policy (`Ti.ps1` / `Watch-NVIDIA.ps1`)**:
  - Split high power draw (`average_power_draw` / `instant_power_draw`) into a non-blocking Windows popup warning with 5-minute cooldown (`POWER_WARN`), while strictly preserving hard `STOP.txt` protection for thermal (`>= max_temp_c`), PCIe replay, `WATCHDOG` dumps, and `nvlddmkm` / `WHEA` faults.

### Fixed
- **macOS Guest Kernel Panic (`svguest-agent.pl v0.2.3`)**: Replaced `/usr/bin/top -l 1` CPU polling with `/bin/ps -A -o %cpu=` to eliminate macOS Tahoe XNU `_phys_attribute_test` kernel page-fault panics triggered under WHPX.
- **stderr Interleaving False Positives (`watch.py`)**: Hardened `guest_display_bad_re` with strict token boundaries and added `stdout`/`stderr` UTF-8 error replacement (`reconfigure(errors='replace')`) to prevent false-positive `Guest display outside profile` halts or GBK `UnicodeEncodeError` crashes.

### Known Limitations (Explicit)
- Real macOS testing on RTX 5060 Ti confirmed audio pop frequency and amplitude dropped substantially (`gap=1`: `210` over 159.1 min in v0.8.3 -> `0` over 11.3 min in v0.8.4 and `0` over 19.6 min in v0.8.4.1), **but occasional subtle audio pops still remain**.
- Logic Pro compatibility, multi-hour soak on this clean public build, and multi-GPU coverage remain **unverified**.

---

## [v0.8.2-alpha.2] — 2026-12-21 (Core v0.8.2 + Manager v0.2.4)

- Full public engineering hardening: dynamic GPU UUID/PCI config (`gpu.json`), dynamic memory safety thresholds, `VmIdentityService` (Win32 PID + kernel creation `FILETIME`), atomic `O_CREAT|O_EXCL` disk lock, `schema: 2` Check/Firmware fingerprint invalidation, multi-word Apple SMC OSK redaction, Unicode/space path support, PowerShell 5.1 UTF-8 BOM enforcement, and 4-job GitHub Actions CI.
- Clean public rebuild verified on real macOS Tahoe (RTX 5060 Ti, 12/19 interactive checks passed, 4m 52s session).

## [v0.8.2-alpha.1] — 2026-12-21 (Core v0.8.2 + Manager v0.2.4)

- Initial public open-source pre-release of SVMetal Core and SVMetal Manager.
