# SVMetal Architecture

## 1. One Project, Two Products + Internal Guest Component

SVMetal maintains strict separation of concerns between low-level virtualization orchestration (**Core**) and daily user management (**Manager**):

| Layer | Directory | Current Version | License | Responsibility |
|---|---|---|---|---|
| **SVMetal Core** | `core/` | `v0.8.2` | MIT (orchestration) + `GPL-2.0-or-later OR LGPL-3.0-or-later` (`core/patches/`) | Pinned upstream commits & minimal patches (`reims-vgpu`, `metal2vulkan`), GPU UUID & Vulkan ICD isolation, Modern Standby guard, incremental Windows event guard, 15s monotonic heartbeat & ACPI/Emergency shutdown policy, host loopback services (`SVClip`, `SVTransfer`, `SVShare`, `SVMIDI`, `svaudio_host`), reproducible macOS Tools ISO builder. |
| **SVMetal Manager** | `manager/` | `v0.2.4` | MIT | Standalone Windows C# WPF (.NET Framework 4.8) GUI, versioned Core adapter registry (`manager/adapters/`), live host/GPU/QEMU/guest telemetry, log center, security audit center, unified daily disk pool manager, and desktop/tray integration. |
| **Guest Enhancement Tools** (Internal) | `manager/guest-agent/` + `core/tools-iso/` | Bundled with Manager `v0.2.4` / Core `v0.8.2` | MIT | Zero-Xcode-CLT macOS Perl/shell agents (`svguest-agent.pl`, `svclip-agent.pl`, `svdrop-agent.pl`) packaged into a read-only `SVMETAL_TOOLS` ISO with graphical Finder `.app` one-click installer. |

## 2. Privilege & Safety Isolation Model

1. **Medium-Integrity VM Execution**: `Standard-NVIDIA.ps1` explicitly verifies the process is NOT Administrator and lowers the token integrity level to `S-1-16-8192` before calling `Start-NVIDIA.ps1` -> `watch.py` -> `qemu-system-x86_64.exe`.
2. **Independent Elevated Hardware Monitor**: `Watch-NVIDIA.ps1` runs in a separate UAC-elevated console completely independent of Manager GUI. If Manager crashes or closes, hardware protection stays active.
3. **Concurrent File-Sharing Resilience**: `Watch-NVIDIA.ps1` writes `guard.alive` via `FileStream(OpenOrCreate, Write, FileShare.ReadWrite | Delete)` with 8×25ms retries (never truncating to 0 bytes); Manager's `SecurityService.cs` reads `guard.alive` with `FileShare.ReadWrite | Delete`.
4. **Modern Standby (S0ix) Host Power Guard**: `power_guard.py` calls Win32 `PowerCreateRequest` + `PowerSetRequest(PowerRequestSystemRequired=1, PowerRequestExecutionRequired=3)` without setting `DisplayRequired` — preventing idle Modern Standby sleep while allowing monitor screen-off and Windows lock screen.
5. **Fault Classification & Shutdown Policy**:
   - `HARDWARE_STOP` (`STOP.txt` latched by `Watch-NVIDIA.ps1` for `WATCHDOG`, thermal/power/PCIe replay, `nvlddmkm`, `WHEA`) or `WINDOWS_EVENT_ALERT` -> immediate **`EMERGENCY_HALT` (`QMP quit`)**.
   - `MONITOR_EXITED` / `HEARTBEAT_STALE (> 15s monotonic)` / `OBSERVER_EXITED` -> **`GRACEFUL_ACPI` (`system_powerdown`, 25s grace window)** with `0.2s` emergency hardware interrupt polling.

## 3. Decoupled Display Pipeline

SVMetal decouples six distinct layers rather than tying host window dimensions to guest display validation:
1. macOS guest rendered resolution (`1280×720`, `1920×1080`, `2560×1440`, `2560×1600`)
2. RGFX display mode & declared refresh rate (`60 Hz` / `120 Hz`)
3. Primary scanout surface (`SET_SCANOUT`)
4. Windows host window size (free drag resize, maximize, restore, minimize, Aero Snap, fullscreen)
5. Vulkan Swapchain size (bounded independently, debounced, rate-limited against recreate storms)
6. Windows DPI scaling (verified at `175%` / `168 PPI`)
