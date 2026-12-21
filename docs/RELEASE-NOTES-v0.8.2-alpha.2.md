# SVMetal `v0.8.2-alpha.2` Release Notes (Pre-Release)

> **Release Type**: Alpha / Pre-Release — Public Engineering Hardening Milestone (Core `v0.8.2-alpha.2` + Manager `v0.2.4`)
> **Not a turnkey VM bundle**: Users must supply or build upstream `qemu-reims-vgpu`, OVMF/OpenCore firmware, and their own licensed macOS installation. See [LEGAL-MACOS.md](../LEGAL-MACOS.md).

---

## 1. Highlights of `v0.8.2-alpha.2`

This release focuses entirely on **portability, reproducible builds, lifecycle/security hardening, automated CI, and clean-rebuild real macOS verification** (no new speculative features):

- **Portable, Zero-Hardcoding Deployment**:
  - Eliminated personal-machine hardcoding: dynamic Windows user SID check (no fixed `-1001` RID), dynamic VM memory safety thresholds (`VmGiB + 10 GiB` physical / `VmGiB + 12 GiB` commit), dynamic `%SystemRoot%`, dynamic GPU UUID & PCI ID selection, and full Unicode / spaces / non-`C:` path support.
  - Fixed `Setup-SVMetal.ps1 -CheckOnly` exit codes and 4-stage readiness reporting (`Environment / Build / Firmware / Guest`); made `Setup-SVMetal.ps1` and `Initialize-SVMetalInstance.ps1` idempotent by default.
  - Fixed Python 3.10+ compatibility in `session_guard.py`, Windows `MAX_PATH` (`FTK1011`) in `Build-SVMetalCore.ps1`, QEMU `-L` `share\qemu` auto-detection, automatic discovery of `disks\macOS-Daily.qcow2` when `disks\disks.json` is absent, and Medium-Integrity token drop via `runas.exe /trustlevel:0x20000` + Base64 `-EncodedCommand` in both Manager and `NVIDIA-Mode.cmd`.
- **Reproducible Core Build & Supply-Chain Hardening**:
  - Fixed `Build-SVMetalCore.ps1 -VerifyPatchesOnly` to verify the full `0001 -> 0002 -> 0003` patch stack sequentially in a clean temporary `git worktree`.
  - Pinned local `metal2vulkan` & `metal2vulkan-runtime` crate overrides (`1d75f200`) during Reims builds with `build-provenance.json` output.
  - Added 4-job `windows-latest` GitHub Actions CI (`.github/workflows/ci.yml`) with all Actions pinned to 40-char commit SHAs, `contents: read` least-privilege permissions, and `persist-credentials: false`.
- **Session Identity, Disk Lock & Secret Redaction**:
  - Added `core/scripts/session_guard.py`, `active-session.json`, and `VmIdentityService.cs` (`PID + Win32 GetProcessTimes FILETIME + QMP`) to prevent misidentifying or stopping unrelated third-party QEMU instances.
  - Upgraded exclusive disk locks to atomic `O_CREAT | O_EXCL` with dead-PID stale recovery plus defensive rejection of non-`.lock` or oversized (`> 64 KiB`) paths.
  - Upgraded `passed-Check.txt` / `passed-A-*.txt` to `schema: 2` JSON fingerprints (auto-invalidating on GPU, driver, profile, DLL, or manifest changes).
  - Hardened multi-word Apple SMC OSK (with spaces/parentheses) and Bearer token redaction across `watch.py`, `session_guard.py`, `Collect-NVIDIA.ps1`, and `ManagerLogger.cs`.
  - Scoped Manager single-instance Mutex per installation directory so isolated test copies never collide with a daily installation.

---

## 2. Clean-Rebuild Real macOS Acceptance (`v0.8.2-alpha.2`, RTX 5060 Ti)

Built cleanly from scratch from the public PR #1 source tree (rebuilt `reims_vgpu_c.dll`, `SVMetalManager.exe`, and `svmetal-tools-v082.iso`; zero reused internal binaries) and manually tested by the maintainer on real macOS (`20261221-152100-A-Guest`, `291.86 s` / ~4m 52s, `2560×1600 @ 120Hz`):

- **Passed (12 / 19)**:
  - Manager normal launch, macOS desktop boot, `2560×1600 @ 120Hz` (peak `120.2 FPS` guest new / host unique in `MAILBOX`, `11,400+` frames presented), window/fullscreen/resize scaling, stereo 48 kHz audio playback (`dsound_gaps = 0`, `dsound_errors = 0`), NAT networking & local proxy, bidirectional text clipboard (`win->mac` + `mac->win`, 0 plaintext logged), single-file drag-and-drop, multi-file & folder drag-and-drop, Manager live performance monitoring (`297` NVML samples: `28–38°C`, max `36.05 W`, max `1,816 MiB` VRAM, `PCIe Replay = 0`, `0` Device Lost, `0` WATCHDOG), lock-screen / display-off survival (`Modern Standby` PowerGuard active), and clean guest shutdown (`exit=0`, QMP `guest-shutdown`).
- **Unverified on `v0.8.2-alpha.2` (7 / 19 — explicitly NOT claimed as passed)**:
  - macOS System Information "Metal 3" UI label check *(logs objectively confirmed `72,757` Metal-to-Vulkan completion handlers executed on RTX 5060 Ti, `p99 0.057 ms`, `0 MiB` leaked at exit, but UI label was not inspected)*
  - Unified Guest Agent live pairing & OTA update
  - 30-minute, 60-minute, and 120-minute continuous soak runs on `alpha.2`
  - Long-run zero-drop stability on `alpha.2`
  - Post-shutdown restart / second-boot verification
- **Strict Honesty Note**: Earlier internal R&D 2-hour soak results are **NOT** attributed to `v0.8.2-alpha.2`. Logic Pro & pro low-latency audio are **NOT** yet verified and will be the focus of the next milestone (**Core `v0.9.0` + Manager `v0.3.0`**).

---

## 3. Release Assets

- `SVMetal-Core-v0.8.2-alpha.2-scripts-and-patches.zip` — Core scripts, configs, tests, docs, and upstream source patches (`MIT` + `GPL-2.0-or-later OR LGPL-3.0-or-later` for patches)
- `SVMetal-Manager-v0.2.4-alpha.2-win-x64.zip` — First-party `SVMetalManager.exe` (`MIT`) + license notices
- `svmetal-tools-v0.8.2-alpha.2.iso` — Reproducible read-only macOS Guest Enhancement companion ISO (`MIT`)
- `SHA256SUMS.txt` — SHA-256 verification checksums for all release assets
