# Security Policy

## 1. SVMetal Security & Isolation Model

SVMetal is designed around defense-in-depth for running GPU-accelerated VMs on Windows 11:

- **Privilege Separation**: QEMU and Reims vGPU execute strictly under a **Medium Integrity (`S-1-16-8192`)** non-administrator token (`Standard-NVIDIA.ps1`). Only the independent hardware safety monitor (`Watch-NVIDIA.ps1`) runs in a separate elevated console (standard Windows UAC prompt; UAC is never bypassed).
- **Strict GPU UUID & Vulkan ICD Isolation**: SVMetal locks execution to a single user-configured NVIDIA GPU UUID (`core/config/gpu.json`) via process-scoped `VK_DRIVER_FILES` / `VK_LOADER_DRIVERS_SELECT`, without modifying Windows global ICD registry keys, TDR settings, BIOS, drivers, or GPU power/overclocking limits.
- **Loopback-Only Local Services**: All host services (`GuestHub :18095`, `SVTransfer :18090`, `SVShare :18080`, `SVClip` serial bridge) bind strictly to `127.0.0.1` (never exposed to LAN or public internet) and do not modify Windows Firewall rules.
- **Authenticated Guest Hub & Command Whitelist**: The Manager ↔ macOS Guest Agent channel (`127.0.0.1:18095`) requires a locally generated 256-bit hex pairing token (`X-SVMetal-Token`) and enforces a strict command whitelist — **no arbitrary remote shell execution** is exposed.
- **Zero Plaintext Clipboard Logging**: `svclip_host.py` and `svclip-agent.pl` never write clipboard contents into logs.
- **Path Traversal & Symlink Protection**: `svtransfer_host.py` only authorizes files/folders explicitly dropped by the host user, rejects path traversal / symlinks / Windows reparse points, and validates every transfer with SHA-256 before atomic commit.
- **Safety Latch (`STOP.txt`)**: Hardware faults (`WATCHDOG`, `nvlddmkm` / `WHEA`, `ERROR_DEVICE_LOST`, PCIe replay increment, thermal/power limits) immediately halt execution and latch `STOP.txt`. SVMetal Manager **never** auto-clears `STOP.txt`.

## 2. Reporting a Vulnerability

If you discover a security vulnerability in SVMetal Core scripts, SVMetal Manager, or the Guest Enhancement agents:

1. **Do NOT** open a public GitHub Issue containing exploit details or sensitive logs.
2. Use **GitHub Private Vulnerability Reporting** (Security Advisories) on this repository once enabled, or contact the repository maintainer privately.
3. Please include:
   - Affected component (`Core` or `Manager`) and version;
   - Clear reproduction steps;
   - Impact assessment.
4. **Never attach** personal `qcow2` disks, Windows crash dumps (`.dmp`), GPU UUIDs, serial numbers, auth tokens (`*.token`), or Apple keys to bug reports.
