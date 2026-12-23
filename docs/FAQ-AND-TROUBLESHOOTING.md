# FAQ & Troubleshooting

## Frequently Asked Questions

### 1. Is SVMetal a turnkey, one-click macOS VM installer?
**No.** SVMetal is an **Alpha / Pre-Release** virtualization orchestration stack and Windows desktop manager. For legal and open-source licensing compliance (see [LEGAL-MACOS.md](../LEGAL-MACOS.md) and [THIRD_PARTY_LICENSES.md](../THIRD_PARTY_LICENSES.md)), SVMetal does **not** ship macOS installer images, `.qcow2` disks, Apple SMC OSK keys, OpenCore/OVMF firmware binaries, or prebuilt QEMU/MSYS2 DLL bundles.

### 2. Are audio pops completely fixed in Core v0.8.4.1?
**No — substantially reduced, not completely eliminated.** Core `v0.8.4.1` introduces a 400 ms `studio` DirectSound ring, 120 ms reserve, native `f32` output (auto-falling back to `s16`), Windows MMCSS `Pro Audio` thread boost, 4 ms recovery fade-in, smooth trim, and automatic host sample-rate matching. On real macOS Tahoe, this dropped `gap=1` underruns from `210` (159.1 min) to `0` (19.6 min) and noticeably lowered both pop frequency and amplitude, **but occasional subtle pops still occur**. Logic Pro compatibility and pro ultra-low-latency audio remain **unverified**.

### 3. How does Global Transparent Proxy (`svnet_tproxy`) work, and why is it off by default?
When `global_proxy` is enabled (via Manager **Network** page or `Switch-Profile.ps1 -GlobalProxy on`), SVMetal starts `svnet_tproxy.exe` (a user-space Go gVisor netstack gateway) attached to QEMU `-netdev socket`. All external guest TCP, UDP/QUIC, and DNS traffic is transparently forwarded to your local host SOCKS5 proxy (auto-detecting v2rayN `127.0.0.1:10808`, Clash Verge Rev `127.0.0.1:7897`, or Clash `127.0.0.1:7890`). If the host proxy stops, external traffic is **blocked (fail-closed)** so nothing leaks direct, while `10.0.2.2` host local services keep working. It is **off by default** in `profile.default.json` so fresh installs without a local SOCKS5 proxy get standard QEMU NAT internet immediately.

### 4. Why did `svguest-agent.pl` change in v0.2.3?
On macOS Tahoe running under WHPX, periodic calls to `/usr/bin/top -l 1` inside the guest triggered intermittent XNU kernel page-fault panics in `_phys_attribute_test` (`vm_map_region_walk`). `svguest-agent.pl v0.2.3` replaces `/usr/bin/top` with `/bin/ps -A -o %cpu=`, eliminating that panic while keeping live CPU telemetry working.

### 5. Why does SVMetal pop up a warning for high GPU power instead of writing `STOP.txt`?
Short transient GPU power spikes during legitimate workloads previously latched `STOP.txt` and forced VM shutdowns even when temperatures and PCIe links were healthy. `Watch-NVIDIA.ps1` now emits a non-blocking Windows popup warning with a 5-minute cooldown (`POWER_WARN`) for power thresholds, while keeping strict hard `STOP.txt` protection for thermal limits (`>= max_temp_c`), PCIe replay errors, `WATCHDOG` dumps, and `nvlddmkm` / `WHEA` driver faults.

### 6. Can I install SVMetal on a non-C drive or in a folder with spaces / Chinese characters?
**Yes.** Setup scripts, `NVIDIA-Mode.cmd`, `Standard-NVIDIA.ps1`, `Initialize-SVMetalInstance.ps1`, `watch.py`, and Manager all use `-LiteralPath`, proper quoting, UTF-8 BOM for non-ASCII PowerShell 5.1 scripts, and dynamic `$env:SystemRoot` resolution.

---

## Common Errors & Remediation

| Symptom / Error | Cause | How to Fix |
|---|---|---|
| `Setup-SVMetal.ps1 -CheckOnly` exits with code `2` | Mandatory host dependencies (`git.exe`, Python 3, Roslyn `csc.exe`, NVIDIA driver, or `nv-vk64.json`) are missing. | Install the missing prerequisite listed in Stage 1. In headless CI without a GPU, pass `-AllowNoGpu`. |
| `Missing global transparent proxy binary: ...\svnet_tproxy.exe` | `global_proxy` is enabled in `profile.json`, but `svnet_tproxy.exe` has not been built or placed in `core\work\`. | Run `powershell -ExecutionPolicy Bypass -File .\core\services\netproxy\Build-NetProxy.ps1` (requires Go 1.23+), copy `svnet_tproxy.exe` from the Core release ZIP into `core\work\`, or disable `global_proxy` to use standard QEMU NAT. |
| Guest has no internet when Global Proxy is ON | Fail-closed protection is active because no live host SOCKS5 proxy was detected on `10808` / `7897` / `7890`. | Start v2rayN or Clash Verge Rev on Windows (or configure `global_proxy_addr`), or turn off **Global Proxy** in Manager **Network** page for direct NAT. |
| `WHPX` fails or QEMU exits immediately on launch | Windows Hypervisor Platform is disabled or nested virtualization conflict. | Enable **Windows Hypervisor Platform** in *Turn Windows features on or off* and reboot Windows. |
| `Keep >= X GiB physical and >= Y GiB commit available` | Dynamic host memory safety guard (`VmGiB + 10 GiB` physical / `VmGiB + 12 GiB` commit). | Free host RAM or re-initialize with smaller `-MemoryMiB` (e.g., `16384`). |
| `Check / Firmware validation marker invalid (... changed)` | GPU UUID, NVIDIA driver, `profile.json`, `manifest.txt`, or `reims_vgpu_c.dll` changed. | Run **Firmware Self-Check** (`NVIDIA-Mode.cmd Check` then `NVIDIA-Mode.cmd Firmware`) to refresh the `schema: 2` fingerprint marker. |
| `STOP.txt` safety lock present (`SecurityLocked`) | Real hardware/driver fault (`WATCHDOG`, `nvlddmkm`, `WHEA`, `DEVICE_LOST`, thermal, PCIe replay) or monitor exit/timeout. | **Never blindly delete `STOP.txt`.** Inspect `core\work\runs\<latest>\` and `guard-*.txt`, archive evidence, confirm hardware health, and only then clear the lock. |
| Bluetooth headphones sound muffled or mono | Windows switched the Bluetooth headset to 16 kHz HFP hands-free mode when microphone capture opened. | Keep **Microphone Input** (`audio_input`) disabled in Manager **Audio Diagnostics** when using Bluetooth headphones, or set a non-Bluetooth microphone as the Windows default capture device. |
| `SVTransfer failed to bind 127.0.0.1:18090` | Another process occupies port `18090`. | Change `drop_port` in `profile.json` / Manager Config, or stop the conflicting local listener. |
