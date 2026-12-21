# Contributing to SVMetal

Thank you for your interest in contributing to **SVMetal**!

## 1. Project Scope: One Project, Two Products

SVMetal is organized as one repository containing two tightly coordinated products:
- **SVMetal Core (`core/`)**: Pinned upstream commits + minimal source patches (`Reims vGPU`, `Metal2Vulkan`), GPU/stability/power monitoring guards, host loopback services, and macOS Tools ISO builder.
- **SVMetal Manager (`manager/`)**: MIT-licensed C# WPF (.NET Framework 4.8) Windows desktop management application, Core version adapters, and built-in macOS Guest Enhancement agent (`manager/guest-agent/`).

## 2. Upstream-First Contribution Policy

Whenever a bug fix or improvement has general value for upstream **Reims vGPU**, **Metal2Vulkan**, or **QEMU**, we strongly prefer submitting it upstream rather than growing downstream patch debt:

- **`steelbrain/reims-vgpu`**: Respect upstream's *"No switches for tuning"* rule (no new tuning environment variables) and run `crates/reims-vgpu-window` feature guard tests.
- **`steelbrain/metal2vulkan`**: Respect `tests::one_path` (no vendor/device/UUID/env branching in product code).
- **`steelbrain/qemu-reims-vgpu`**: Follow QEMU's `docs/devel/code-provenance.rst` strictly — **AI-generated C code patches are prohibited upstream** (submit clean bug report issues with traces instead).

## 3. Licensing Rules for Contributions

- Contributions to `manager/`, `core/scripts/`, `core/services/`, `core/tools-iso/`, `core/tests/`, and `docs/` are contributed under the **MIT License**.
- Contributions to `core/patches/reims-vgpu/` or `core/patches/metal2vulkan/` MUST comply with `GPL-2.0-or-later OR LGPL-3.0-or-later`.

## 4. Strict Privacy & Legal Checklist Before Opening a PR

Before submitting any pull request, confirm:
- [ ] No hardcoded local paths (`C:\Users\...`), hostnames, GPU UUIDs, MAC addresses, or personal proxy ports.
- [ ] No Apple SMC OSK keys, macOS images, `.qcow2` disks, `OVMF_*.fd`, `opencore.qcow2`, `.dmp` dumps, or `*.token` files.
- [ ] No compiled third-party binaries or MSYS2 DLLs committed to Git.
- [ ] Honesty in testing: clearly distinguish **host/simulation tests** from **real macOS guest verification**.
- [ ] All automated tests pass:
  - `python -X utf8 core/tests/test_v082_stability_guard.py`
  - `powershell -File manager/source/Build-Manager.ps1`
  - `manager/releases/v0.2.4/SVMetalManager.exe --hub-self-test`
