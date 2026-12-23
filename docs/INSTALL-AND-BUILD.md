# Fresh Windows 11 Build & Deployment Guide

This guide walks through setting up **SVMetal Core v0.8.4.1** and **SVMetal Manager v0.2.6** on a brand-new Windows 11 x64 machine with zero personal path dependencies.

## 1. Prerequisites

1. **Windows 11 x64** with **Windows Hypervisor Platform (WHPX)** enabled (*Turn Windows features on or off* -> *Windows Hypervisor Platform*).
2. **NVIDIA Vulkan-capable GPU** with an up-to-date NVIDIA Game Ready / Studio driver (`nvidia-smi.exe` available in `System32`).
3. **Git for Windows** (`git.exe` on `PATH`).
4. **Python 3.10+** (`python.exe` on `PATH`, or set `$env:SVMETAL_PYTHON`). No pip packages are required.
5. **Visual Studio 2022** or **Visual Studio Build Tools 2022** with `.NET desktop build tools` (provides Roslyn `csc.exe` targeting system `.NET Framework 4.8`).
6. **Go 1.23+** (`go.exe` on `PATH`, optional — needed only to rebuild `svnet_tproxy.exe` from source for Global Transparent Proxy).
7. **Rust (`rustup`)** + **MSYS2 MINGW64** (to build `reims_vgpu_c.dll` and patched `qemu-system-x86_64.exe` from pinned upstream commits).

## 2. Build SVMetal Manager v0.2.6 (MIT)

```powershell
# Compiles manager\releases\v0.2.6\SVMetalManager.exe + SHA-256 sidecar
powershell -ExecutionPolicy Bypass -File .\manager\source\Build-Manager.ps1 -Version 0.2.6

# Run headless loopback protocol, token auth, command whitelist, OSK redaction, and PID guard self-test
.\manager\releases\v0.2.6\SVMetalManager.exe --hub-self-test

# Optional: create Desktop shortcuts ("SVMetal Manager" and "SVMetal 快速启动")
powershell -ExecutionPolicy Bypass -File .\manager\source\Create-Shortcuts.ps1 -Version 0.2.6
```

## 3. Build Read-Only macOS Companion Tools ISO (`svguest-agent.pl v0.2.3`)

```powershell
# Deterministic pure-Windows IMAPI2 build from core/tools-iso/payload/ + manager/guest-agent/
powershell -ExecutionPolicy Bypass -File .\core\tools-iso\Build-ToolsIso.ps1
python -X utf8 .\core\tools-iso\verify_iso.py .\core\tools-iso\svmetal-tools-v0841.iso
```

Outputs `core\tools-iso\svmetal-tools-v0841.iso` and `core\tools-iso\svmetal-tools-v0841.iso.sha256` (gitignored).

## 4. Build Global Transparent Proxy Gateway (`svnet_tproxy.exe`, Optional)

```powershell
# Runs offline gVisor netstack E2E unit test and compiles core\work\svnet_tproxy.exe + .sha256
powershell -ExecutionPolicy Bypass -File .\core\services\netproxy\Build-NetProxy.ps1 -RunTests
```

If you only need standard QEMU user-mode NAT (`global_proxy: false`, default on fresh installs), `svnet_tproxy.exe` is optional.

## 5. Configure Target NVIDIA GPU (Local, Gitignored)

```powershell
# Queries nvidia-smi and locks your selected NVIDIA GPU UUID into core/config/gpu.json
powershell -ExecutionPolicy Bypass -File .\core\scripts\Configure-Gpu.ps1
```

## 6. Build Upstream Reims vGPU & Patched QEMU Audio Stack

```powershell
# Verify all 3 upstream patch stacks (reims-vgpu, metal2vulkan, qemu-reims-vgpu 0001..0003) sequentially
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1 -VerifyPatchesOnly

# Full fetch + patch + cargo build --release -p reims-vgpu-c (also syncs & patches qemu-reims-vgpu)
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1
```

Then, inside an **MSYS2 MINGW64** shell, compile `qemu-system-x86_64.exe` with the DirectSound studio/f32/MMCSS audio patch stack (`core/patches/qemu-reims-vgpu/0001..0003`):

```bash
bash core/scripts/Build-QemuAudio.sh --reims-lib-dir <path-to-reims-release-dir> --jobs 8
```

This installs `qemu-system-x86_64.exe` directly into `core/work/qemu/bin/`. Copy the required MSYS2 MINGW64 runtime DLLs alongside it (or run from an MSYS2-populated `core/work/qemu/bin/`).

> **Note**: Patches `0002` and `0003` are maintained locally in SVMetal and have **not** been upstreamed to QEMU. See [core/patches/qemu-reims-vgpu/README.md](../core/patches/qemu-reims-vgpu/README.md).

## 7. Supply Your Own Firmware & Licensed macOS Disk

In compliance with [LEGAL-MACOS.md](../LEGAL-MACOS.md) and [THIRD_PARTY_LICENSES.md](../THIRD_PARTY_LICENSES.md), place into `core\work\instance\`:
- `OVMF_CODE.fd` and `OVMF_VARS.fd` (from EDK II / QEMU)
- `opencore.qcow2` (from Acidanthera OpenCorePkg / Reims tooling)
- `ReimsGraphics-*.rom` (from Reims vGPU build)
- Your licensed macOS virtual disk (e.g., `disks\macOS-Daily.qcow2`)

Render machine-local configs (`args.json`, `vm.toml`, `profile.json`, `manifest.txt`):

```powershell
powershell -ExecutionPolicy Bypass -File .\core\scripts\Initialize-SVMetalInstance.ps1 `
  -QemuDir ".\core\work\qemu" `
  -InstanceDir ".\core\work\instance" `
  -GuestDiskPath ".\disks\macOS-Daily.qcow2"
```

## 8. Run Automated Host Verification (No Guest Boot)

```powershell
python -X utf8 .\core\tests\test_v082_stability_guard.py
python -X utf8 .\core\tests\test_v083_watch_display_regex.py
python -X utf8 .\core\tests\test_v0841_audio_and_guard.py
python -X utf8 .\core\tests\test_svtransfer_e2e.py --ci --headless
python -X utf8 .\scripts\Audit-PublicRelease.py
```

## 9. Launch & Install Guest Enhancements

1. Open **SVMetal Manager** (`manager\releases\v0.2.6\SVMetalManager.exe`), verify your GPU UUID in **Settings** (`系统设置`) and security checks in **Security Center** (`安全中心`).
2. Start the independent Administrator monitor via UAC (**启动独立管理员监控**), run **Firmware Self-Check** (**无盘 Firmware 自检**), and then boot macOS manually.
3. Inside macOS Finder, open `/Volumes/SVMETAL_TOOLS` and double-click **`Install SVMetal Agent.app`** to install `svguest-agent.pl v0.2.3` (automatic clipboard, drag-and-drop, and safe `ps`-based telemetry without Xcode CLT).
