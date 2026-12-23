# SVMetal v0.8.4.1-alpha.1 (Pre-Release)

**SVMetal Core `v0.8.4.1` + SVMetal Manager `v0.2.6` + Guest Agent `v0.2.3`**

> **Pre-Release / Alpha Notice**: This release consolidates the **v0.8.3** (Global Transparent Proxy + Guest Agent `v0.2.3`), **v0.8.4**, and **v0.8.4.1** (DirectSound Studio/f32/MMCSS audio stability) improvements onto the hardened public `v0.8.2-alpha.2` engineering base. It is **not** a turnkey macOS bundle and does **not** claim zero-pop audio or Logic Pro compatibility.

---

## Highlights

### 1. Audio Stability Stack (`studio` Profile — Core v0.8.4 & v0.8.4.1)
- **Reproducible QEMU Audio Patch Stack** (`core/patches/qemu-reims-vgpu/0001..0003` + `core/scripts/Build-QemuAudio.sh`):
  - `0001`: Backport of upstream `qemu-reims-vgpu` audio fixes (`992d4da2..1973cecf`, fixing `#308` short-buffer deadlock & upgrading Sinc resampling).
  - `0002` *(local SVMetal patch, not upstreamed)*: `studio` 400 ms DirectSound ring headroom, 120 ms reserve, 100..150 ms trim floor.
  - `0003` *(local SVMetal patch, not upstreamed)*: Windows **MMCSS (`Pro Audio`)** thread priority boost, native **32-bit IEEE float (`f32`)** DirectSound output (auto-fallback to `s16`), **4 ms cosine fade-in** on start/recovery, and smooth clock trim.
- **Automatic Host Sample-Rate Matching**: Reads the Windows default render endpoint mix format via CoreAudio COM (`audio_auto_sample_rate: true`) rather than hardcoding 44.1 kHz or 48 kHz globally.
- **`AboveNormal` QEMU Priority** (`qemu_priority: "above_normal"`) & `audio_timer_delayed` telemetry tracking.
- **Honest Real-macOS Status**: On real macOS Tahoe (RTX 5060 Ti), `gap=1` underruns dropped from **`210`** (`159.1 min` in `v0.8.3`) to **`0`** (`11.3 min` in `v0.8.4` and `19.6 min` in `v0.8.4.1`), and user listening confirmed both pop frequency and amplitude dropped significantly. **However, occasional subtle pops still remain on real macOS** and are tracked as an open issue.

### 2. Global Transparent Proxy (`svnet_tproxy` — Core v0.8.3 + Manager v0.2.6)
- Reproducible Go user-space L2/L3 gateway (`core/services/netproxy/`, gVisor netstack) attached over QEMU `-netdev socket`.
- Transparently routes all external guest **TCP, UDP/QUIC, and DNS** traffic through the host's local SOCKS5 proxy (auto-detects v2rayN `10808`, Clash Verge Rev `7897`, Clash `7890`, or custom loopback address).
- **Fail-Closed**: Immediately blocks external traffic when the host proxy disconnects and auto-recovers on reconnect, while always keeping `10.0.2.2` host local services (clipboard, drag-and-drop, Guest Hub, WebDAV, MIDI) reachable.
- Default is `global_proxy: false` in `profile.default.json` so fresh installs without a local proxy get standard QEMU NAT out of the box; toggle with one click in Manager **Network** (`网络管理`).

### 3. Stability, Safety & Guest Agent Fixes
- **`svguest-agent.pl v0.2.3`**: Replaced `/usr/bin/top` with `/bin/ps -A -o %cpu=` to eliminate macOS Tahoe XNU `_phys_attribute_test` kernel page-fault panics under WHPX.
- **GPU High-Power Popup Alert (`Ti.ps1` / `Watch-NVIDIA.ps1`)**: High power draw now triggers a non-blocking Windows warning popup (5-min cooldown, logged as `POWER_WARN`) instead of writing `STOP.txt`; thermal (`>= max_temp_c`), PCIe replay, `WATCHDOG`, and `nvlddmkm` / `WHEA` hard locks remain strictly enforced.
- **Audio Input / Microphone UI (Manager v0.2.6)**: Independent microphone toggle, Windows microphone privacy check, and live default capture meter on **Audio Diagnostics** (`音频诊断`).
- **`watch.py` Hardening**: Token-bounded `guest_display_bad_re` prevents false-positive halts when C/Rust stderr lines interleave, plus `stdout`/`stderr` UTF-8 replacement under isolated `python -I`.

---

## Release Assets

| Asset | Contents | License |
|---|---|---|
| `SVMetalManager-v0.2.6-win-x64.zip` | Prebuilt `SVMetalManager.exe` (`.NET Framework 4.8 x64`), adapters, assets, config template, `svguest-agent.pl v0.2.3`, notices | MIT |
| `SVMetal-Core-v0.8.4.1-alpha.1-scripts-and-patches.zip` | Core orchestration scripts, all 3 upstream patch stacks (`reims-vgpu`, `metal2vulkan`, `qemu-reims-vgpu`), `Build-QemuAudio.sh`, Go source + prebuilt `svnet_tproxy.exe`, tests, setup/audit scripts, licenses & notices | MIT + Upstream Patch Licenses (`GPL-2.0` / `LGPL-3.0`) + `Apache-2.0`/`BSD-3-Clause` (gVisor/Go) |
| `svmetal-tools-v0841.iso` | Read-only macOS companion ISO (`SVMETAL_TOOLS`) with graphical `Install SVMetal Agent.app` & `svguest-agent.pl v0.2.3` | MIT |
| `SHA256SUMS.txt` | Verified SHA-256 checksums for all release assets | — |

> **Not Bundled**: `qemu-system-x86_64.exe` (~85 MSYS2 DLLs), `reims_vgpu_c.dll`, `OVMF_*.fd`, `opencore.qcow2`, `ReimsGraphics-*.rom`, macOS disks/installers, or Apple SMC OSK keys. See [INSTALL-AND-BUILD.md](INSTALL-AND-BUILD.md) and [THIRD_PARTY_LICENSES.md](../THIRD_PARTY_LICENSES.md).

---

## Upstream Provenance & AI Assistance Notice

SVMetal is developed with AI-assisted engineering under human direction and real hardware verification. In compliance with QEMU's `docs/devel/code-provenance.rst`, patches `core/patches/qemu-reims-vgpu/0002..0003` have **not** been submitted upstream; only empirical findings and technical proposals have been shared in `steelbrain/reims-vgpu` (`#308`, `#222`, `#338`).
