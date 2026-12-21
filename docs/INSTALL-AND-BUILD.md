# Fresh Windows 11 Build & Deployment Guide

This guide walks through setting up **SVMetal Core v0.8.2** and **SVMetal Manager v0.2.4** on a brand-new Windows 11 x64 machine with zero personal path dependencies.

## 1. Prerequisites

1. **Windows 11 x64** with **Windows Hypervisor Platform (WHPX)** enabled (*Turn Windows features on or off* -> *Windows Hypervisor Platform*).
2. **NVIDIA Vulkan-capable GPU** with an up-to-date NVIDIA Game Ready / Studio driver (`nvidia-smi.exe` available in `System32`).
3. **Git for Windows** (`git.exe` on `PATH`).
4. **Python 3.10+** (`python.exe` on `PATH`, or set `$env:SVMETAL_PYTHON`). No pip packages are required.
5. **Visual Studio 2022** or **Visual Studio Build Tools 2022** with `.NET desktop build tools` (provides Roslyn `csc.exe` targeting system `.NET Framework 4.8`).
6. **Rust (`rustup`)** + **MSYS2** (only needed if building `reims_vgpu_c.dll` and `qemu-reims-vgpu` from upstream source).

## 2. Build SVMetal Manager v0.2.4 (MIT)

```powershell
# Compiles manager\releases\v0.2.4\SVMetalManager.exe + SHA-256 sidecar
powershell -ExecutionPolicy Bypass -File .\manager\source\Build-Manager.ps1 -Version 0.2.4

# Run headless loopback protocol, token auth, command whitelist, and disk guard self-test
.\manager\releases\v0.2.4\SVMetalManager.exe --hub-self-test

# Optional: run full 13-page WPF GUI + DPI + theme smoke test
.\manager\releases\v0.2.4\SVMetalManager.exe --smoke-test

# Optional: create Desktop shortcuts ("SVMetal Manager" and "SVMetal 快速启动")
powershell -ExecutionPolicy Bypass -File .\manager\source\Create-Shortcuts.ps1 -Version 0.2.4
```

## 3. Build Read-Only macOS Companion Tools ISO

```powershell
# Deterministic pure-Windows IMAPI2 build from core/tools-iso/payload/ + manager/guest-agent/
powershell -ExecutionPolicy Bypass -File .\core\tools-iso\Build-ToolsIso.ps1
```

Outputs `core\tools-iso\svmetal-tools-v082.iso` and `core\tools-iso\svmetal-tools-v082.iso.sha256` (gitignored).

## 4. Configure Target NVIDIA GPU (Local, Gitignored)

```powershell
# Queries nvidia-smi and locks your selected NVIDIA GPU UUID into core/config/gpu.json
powershell -ExecutionPolicy Bypass -File .\core\scripts\Configure-Gpu.ps1
```

## 5. Build Upstream Reims vGPU & QEMU (Pinned Commits + Patches)

```powershell
# Verify patches cleanly apply against pinned upstream commits without building
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1 -VerifyPatchesOnly

# Full fetch + patch + cargo build --release -p reims-vgpu-c
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1
```

Follow the official [steelbrain/reims-vgpu](https://github.com/steelbrain/reims-vgpu) documentation to build `qemu-system-x86_64.exe` from the pinned `qemu-reims-vgpu` commit (`6770eb3195623444f7624ec2c86f2d998f54af14`), then place `reims_vgpu_c.dll` into `core\work\qemu\bin\`.

## 6. Supply Your Own Firmware & Licensed macOS Disk

In compliance with [LEGAL-MACOS.md](../LEGAL-MACOS.md) and [THIRD_PARTY_LICENSES.md](../THIRD_PARTY_LICENSES.md), supply and place into `core\work\instance\`:
- `OVMF_CODE.fd` and `OVMF_VARS.fd` (from EDK II / QEMU)
- `opencore.qcow2` (from Acidanthera OpenCorePkg / Reims tooling)
- `ReimsGraphics-*.rom` (from Reims vGPU build)
- Your licensed macOS virtual disk (e.g., `disks\macOS-Daily.qcow2`)

Then render machine-local configs (`args.json`, `vm.toml`, `profile.json`):

```powershell
powershell -ExecutionPolicy Bypass -File .\core\scripts\Initialize-SVMetalInstance.ps1 `
  -QemuDir ".\core\work\qemu" `
  -InstanceDir ".\core\work\instance" `
  -GuestDiskPath ".\disks\macOS-Daily.qcow2"
```

## 7. Run Automated Host Verification (No Guest Boot)

```powershell
# Runs 12/12 Core v0.8.2 stability, Modern Standby, incremental EventRecordID, PID reuse, OSK redaction, fingerprint invalidation, and atomic disk lock tests
python -X utf8 .\core\tests\test_v082_stability_guard.py

# Runs end-to-end SVTransfer file drag-and-drop host protocol test
python -X utf8 .\core\tests\test_svtransfer_e2e.py

# Runs privacy, secret, forbidden-file, and PowerShell 5.1 BOM audit
python -X utf8 .\scripts\Audit-PublicRelease.py
```

## 8. Launch & Install Guest Enhancements

1. Open **SVMetal Manager** (`manager\releases\v0.2.4\SVMetalManager.exe`), verify your GPU UUID in **Settings** (`系统设置`) and security checks in **Security Center** (`安全中心`).
2. Start the independent Administrator monitor via UAC (**启动独立管理员监控**), run **Firmware Self-Check** (**无盘 Firmware 自检**), and then boot macOS manually.
3. Inside macOS Finder, open `/Volumes/SVMETAL_TOOLS` and double-click **`Install SVMetal Agent.app`** to enable automatic clipboard, drag-and-drop, proxy sync, and guest telemetry without using Terminal.
