# Third-Party Licenses & Redistribution Obligations

This document audits every third-party software dependency used by SVMetal Core and SVMetal Manager, and states exact source, patch, and binary redistribution obligations.

## 1. Dependency License Matrix

| Component | Upstream Repository / Source | License (SPDX) | Included in SVMetal Git Repo? | Redistribution Obligations |
|---|---|---|---|---|
| **Reims vGPU** | `steelbrain/reims-vgpu` (`85d71eb0`) | `GPL-2.0-or-later OR LGPL-3.0-or-later` | **Patch only** (`core/patches/reims-vgpu/`) | Source patches inherit `GPL-2.0-or-later OR LGPL-3.0-or-later`. If distributing compiled `reims_vgpu_c.dll`, you MUST provide complete corresponding source (upstream commit + patch) and full license texts. |
| **Metal2Vulkan** | `steelbrain/metal2vulkan` (`1d75f200` / `2868a1c5`) | `GPL-2.0-or-later OR LGPL-3.0-or-later` | **Patches only** (`core/patches/metal2vulkan/`) | Source patches inherit `GPL-2.0-or-later OR LGPL-3.0-or-later`. Any binary distribution requires corresponding source and license texts. |
| **QEMU (`qemu-reims-vgpu`)** | `steelbrain/qemu-reims-vgpu` (`6770eb31`) | `GPL-2.0-only` (emulator overall; `audio/dsoundaudio.c` carries MIT header) | **Patches only** (`core/patches/qemu-reims-vgpu/0001..0003`) | **NEVER** bundle `qemu-system-x86_64.exe` without full GPL-2.0 Complete Corresponding Source (CCS). Patch `0001` is an upstream backport (`992d4da2..1973cecf`); patches `0002` and `0003` are **local SVMetal patches** not submitted upstream in compliance with QEMU's `docs/devel/code-provenance.rst` AI policy. Public distribution here does **not** imply upstream acceptance. |
| **gVisor netstack** (`gvisor.dev/gvisor`) | `google/gvisor` (`v0.0.0-20250523182742-eede7a881b20`) | `Apache-2.0` | **Go module dependency** (`core/services/netproxy/go.mod`) | Permissive Apache-2.0; retain attribution & NOTICE when distributing compiled `svnet_tproxy.exe`. |
| **Google B-Tree & Go x/sys, x/time** | `github.com/google/btree` (`v1.1.2`), `golang.org/x/sys` (`v0.26.0`), `golang.org/x/time` (`v0.7.0`) | `Apache-2.0` / `BSD-3-Clause` | **Go module dependencies** (`core/services/netproxy/go.mod`) | Permissive; retain attribution in `NOTICE` when distributing `svnet_tproxy.exe`. |
| **MSYS2 / MinGW Runtime DLLs** (`libgtk-3`, `libglib-2.0`, `libgnutls-30`, `libssl`, `libgstreamer`, `libspice-server`, `libslirp`, `libusb-1.0`, `vaon12_drv_video.dll`, etc.) | MSYS2 / Upstream projects | Mixed: `GPL-2.0`, `GPL-3.0`, `LGPL-2.1`, `LGPL-3.0`, `Apache-2.0`, `MPL-2.0`, `MIT`, `BSD`, `Zlib` | **No** (built/installed locally by user) | **Do NOT redistribute** MSYS2 DLL bundles in GitHub Releases unless accompanied by exact corresponding source tarballs and notices for all ~85 DLLs. |
| **SDL3** (`sdl3-sys =0.7.2`) | `libsdl-org/SDL` | `Zlib` | **No** (fetched via Cargo/MSYS2 at build time) | Permissive; retain Zlib copyright notice if redistributed. |
| **Rust Crates** (`ash`, `zerocopy`, `log`, `windows-sys`, `objc2`) | `crates.io` | Mostly `MIT OR Apache-2.0` / `BSD-2-Clause` | **No** (fetched by Cargo at build time) | Follow each crate's license if shipping compiled Rust binaries. |
| **OpenCore** | `acidanthera/OpenCorePkg` | `BSD-3-Clause` | **No** (user-supplied) | Permissive BSD-3-Clause; SVMetal does not redistribute `opencore.qcow2` or SMBIOS configs. |
| **OVMF / EDK II** | `tianocore/edk2` | `BSD-2-Clause-Patent` | **No** (user-supplied) | Permissive BSD-2-Clause-Patent; SVMetal does not redistribute `OVMF_CODE.fd` or `OVMF_VARS.fd`. |
| **.NET Framework 4.8 WPF** | Microsoft Windows OS Component | Windows OS System Component | **No** (pre-installed on Windows 10/11) | Manager dynamically targets system-installed .NET Framework 4.8 assemblies without bundling Microsoft redistributables. |
| **Python 3 Standard Library** | Python Software Foundation | `PSF-2.0` | **No** (user-installed Python 3.10+) | Core scripts use Python stdlib only (`ctypes`, `http.server`, `socket`, `tkinter`, etc.), zero third-party pip packages required. |
| **macOS System Perl / POSIX / CoreAudio / AppKit** | Apple macOS OS Component | Apple Proprietary OS | **No** (already present inside user's licensed macOS) | Guest enhancement scripts invoke only built-in macOS tools (`perl`, `ps`, `pbcopy`/`pbpaste`, `networksetup`, `launchctl`, `osascript`); zero Xcode CLT required. |

## 2. Licensing Boundary Between SVMetal Manager (`manager/`) and Upstream Copyleft Components

The following engineering architecture underpins SVMetal Manager's choice of the MIT License (this is a technical boundary description, **not formal legal advice**):
1. **Strict Process & IPC Boundary**: Manager is written from scratch in C# WPF (.NET Framework 4.8). It does **not** link against, compile with, or statically/dynamically embed any GPL/LGPL libraries from QEMU, Reims vGPU, or Metal2Vulkan.
2. **Arm's-Length Interaction Only**: Manager invokes external PowerShell/Python launchers, reads/writes JSON profile files, communicates with QEMU via local QMP JSON sockets, and talks to the macOS guest enhancement agent via loopback HTTP (`127.0.0.1`).
3. **Separate Executables**: Executing external programs via `Process.Start` and exchanging structured JSON/text files across process boundaries keeps Manager separate from the GPL/LGPL binaries. Downstream redistributors remain responsible for their own legal compliance review.
4. **Clear Boundary with `core/patches/`**: All patches modifying `reims-vgpu`, `metal2vulkan`, or `qemu-reims-vgpu` live exclusively under `core/patches/` and retain their upstream copyleft/file licenses (`GPL-2.0-or-later OR LGPL-3.0-or-later` for Reims/Metal2Vulkan; `GPL-2.0-only` / per-file MIT for QEMU).

## 3. Binary Redistribution Policy for GitHub Releases

- **Allowed First-Party Release Assets**:
  - `SVMetalManager-v0.2.6-win-x64.zip` (compiled solely from MIT-licensed `manager/source/` + `.NET Framework 4.8` system references).
  - `SVMetal-Core-v0.8.4.1-alpha.1-scripts-and-patches.zip` (SVMetal scripts + upstream-licensed patches + full `LICENSES/` + first-party Go `svnet_tproxy.exe` compiled with permissive Apache-2.0/BSD-3-Clause Go dependencies and accompanied by `NOTICE` + full source).
  - `svmetal-tools-v0841.iso` (read-only ISO containing 100% original MIT-licensed macOS guest enhancement scripts, including `svguest-agent.pl v0.2.3`).
- **Explicitly Excluded from GitHub Releases**:
  - Compiled `qemu-system-x86_64.exe` and the ~85 MSYS2 DLLs (to avoid incomplete GPL/LGPL Complete Corresponding Source risk).
  - Compiled `reims_vgpu_c.dll` unless paired with a verified complete source archive matching exact `Cargo.lock` + `reims-vgpu` + `metal2vulkan` commits.
  - Any macOS installer images, `.qcow2` disks, `OVMF_*.fd`, `opencore.qcow2`, `ReimsGraphics-*.rom`, or Apple SMC keys.
