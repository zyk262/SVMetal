# QEMU (`steelbrain/qemu-reims-vgpu`) Audio Patch Stack for SVMetal Core v0.8.4.1

This directory contains the reproducible sequential patch stack applied on top of pinned upstream `steelbrain/qemu-reims-vgpu` commit `6770eb3195623444f7624ec2c86f2d998f54af14` (branch `steelbrain/reims-vgpu-rebase-2`).

## License & Upstream Provenance Notice

- **Upstream License**: QEMU (`qemu-reims-vgpu`) is licensed primarily under **GNU General Public License v2.0 only (`GPL-2.0-only`)**, with specific source files under compatible licenses (e.g., `audio/dsoundaudio.c` carries an MIT header in upstream QEMU).
- **Upstream Code Provenance / AI Policy**: Upstream QEMU enforces strict contributor rules (`docs/devel/code-provenance.rst`), including restrictions on AI-generated patches. In compliance with upstream policy, SVMetal **has NOT submitted** patches `0002` or `0003` as upstream QEMU pull requests. Only empirical telemetry reports and technical suggestions have been shared in `steelbrain/reims-vgpu` issues (`#308`, `#222`, `#338`).
- **Status**: Distributing these patches in SVMetal Core does **not** imply upstream review or acceptance. They are maintained locally by SVMetal for reproducible Windows 11 DirectSound music-production stability builds.

## Sequential Patch Stack

1. **`0001-upstream-20261222-audio-fixes-992d4da2-to-1973cecf.patch`**
   - **Origin**: Backport of upstream `steelbrain/qemu-reims-vgpu` audio commits `992d4da2`..`1973cecf` (`d3ac5b1d`, `1973cecf`, `768ac81d`, `992d4da2`): fixes the DirectSound short-buffer deadlock (`#308`), upgrades resampling (`Sinc`), and improves VirtIO Sound / DirectSound buffering.
   - **Skip if already applied**: `true` (automatically skipped if building against a newer upstream checkout that already contains `1973cecf`).

2. **`0002-svmetal-dsound-studio-headroom.patch`**
   - **Origin**: Local SVMetal Core v0.8.4 patch (not upstreamed).
   - **Purpose**: When `out.buffer-length >= 300 ms` (`studio` profile uses `400 ms`), scales DirectSound ring reserve to `120 ms` and trims toward a `100..150 ms` floor instead of aggressively trimming down to `15..45 ms`, preventing `gap=1` underrun bursts under Windows 11 timer jitter.

3. **`0003-svmetal-dsound-r2-mmcss-fade-smooth-trim.patch`**
   - **Origin**: Local SVMetal Core v0.8.4.1 patch (not upstreamed).
   - **Purpose**:
     - Enables Windows **MMCSS (`Pro Audio`)** thread priority boost via `avrt.dll` (`AvSetMmThreadCharacteristicsW`) on the DirectSound audio thread.
     - Adds native 32-bit IEEE float (`out.format=f32`, `WAVE_FORMAT_IEEE_FLOAT`) output support with automatic fallback to `s16` if an audio endpoint rejects float (`DSERR_BADFORMAT`).
     - Applies a `4 ms` cosine fade-in upon stream start/recovery from underrun to soften step discontinuities without hiding real `gap=1` telemetry.
     - Replaces hard trim jumps with gradual smooth rate adjustment inside the `studio` reserve window.

## Known Limitation (Real macOS)

Real macOS Tahoe testing shows that this patch stack dramatically reduced both pop frequency and amplitude (`gap=1` underruns dropped from `210` over `159.1 min` in v0.8.3 to `0` over `11.3 min` in v0.8.4 and `0` over `19.6 min` in v0.8.4.1). However, **occasional subtle pops still occur on real macOS** and remain an active open issue.

## Building Reproducibly

Use `core/scripts/Build-QemuAudio.sh` inside MSYS2 **MINGW64** after building `reims_vgpu_c.dll` with `core/scripts/Build-SVMetalCore.ps1`.
