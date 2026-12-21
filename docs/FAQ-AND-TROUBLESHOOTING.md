# FAQ & Troubleshooting

## Frequently Asked Questions

### 1. Is SVMetal a turnkey, one-click macOS VM installer?
**No.** SVMetal is an **Alpha / Pre-Release** virtualization orchestration stack and Windows desktop manager. For legal and open-source licensing compliance (see [LEGAL-MACOS.md](../LEGAL-MACOS.md) and [THIRD_PARTY_LICENSES.md](../THIRD_PARTY_LICENSES.md)), SVMetal does **not** ship macOS installer images, `.qcow2` disks, Apple SMC OSK keys, OpenCore/OVMF firmware binaries, or prebuilt QEMU/MSYS2 DLL bundles.

### 2. Which GPUs are verified vs. unsupported?
- **Verified**: **NVIDIA GeForce RTX 5060 Ti** (16 GB / 8 GB class, tested via Thunderbolt 4 eGPU on Windows 11 WHPX).
- **Other NVIDIA Vulkan GPUs**: Supported via dynamic UUID selection (`core/scripts/Configure-Gpu.ps1`), but not yet independently verified by maintainers.
- **AMD Radeon 8060S (RDNA 3.5 iGPU)**: **Known broken** — triggers repeated Windows `WATCHDOG 0x141` / `VK_ERROR_DEVICE_LOST` resets (`steelbrain/reims-vgpu#309`).
- **Lavapipe (CPU software Vulkan)**: Emergency recovery only; very slow desktop rendering.

### 3. Does SVMetal support Logic Pro or ultra-low-latency audio today?
**Not yet verified.** Standard stereo 48 kHz audio output (system alerts, YouTube, continuous playback) works via VirtIO Sound + DirectSound with a `>= 120 ms` ring buffer (`dsound_errors = 0` over 2+ hours). However, **Logic Pro compatibility, CoreMIDI latency, and WASAPI exclusive low-latency audio have not been tested on real macOS yet.**

### 4. Why does SVMetal require an Administrator UAC prompt for `Watch-NVIDIA.ps1`?
SVMetal intentionally splits privileges:
- **QEMU / Reims / Manager** run at **Medium Integrity (`S-1-16-8192`)** with administrator privileges stripped (`Standard-NVIDIA.ps1`).
- **`Watch-NVIDIA.ps1`** runs in a separate elevated console ONLY to read `C:\Windows\LiveKernelReports\WATCHDOG` dumps and Windows System/Application fault events (`nvlddmkm`, `WHEA`). Closing the Manager GUI never stops the independent safety monitor.

### 5. Can I install SVMetal on a non-C drive or in a folder with spaces / Chinese characters?
**Yes.** As of `v0.8.2-alpha.2`, setup scripts, `NVIDIA-Mode.cmd`, `Standard-NVIDIA.ps1`, `Initialize-SVMetalInstance.ps1`, `watch.py`, and Manager use `-LiteralPath`, proper quoting, UTF-8 BOM for non-ASCII PowerShell 5.1 scripts, and dynamic `$env:SystemRoot` resolution.

---

## Common Errors & Remediation

| Symptom / Error | Cause | How to Fix |
|---|---|---|
| `Setup-SVMetal.ps1 -CheckOnly` exits with code `2` | One or more mandatory host dependencies (`git.exe`, Python 3, Roslyn `csc.exe`, NVIDIA driver, or `nv-vk64.json`) are missing. | Read the `[Stage 1] Environment Ready: FAIL (...)` summary and install the listed prerequisite. In headless CI without a GPU, pass `-AllowNoGpu`. |
| `Execution of scripts is disabled on this system` | Default Windows PowerShell execution policy blocks local `.ps1` files. | Invoke scripts with `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1`. |
| `WHPX` fails or QEMU exits immediately on launch | Windows Hypervisor Platform is disabled or nested virtualization conflict. | Enable **Windows Hypervisor Platform** in *Turn Windows features on or off* and reboot Windows. |
| `Missing NVIDIA Vulkan ICD manifest (nv-vk64.json)` | No NVIDIA Vulkan driver found in `%SystemRoot%\System32\DriverStore\FileRepository`. | Install a current NVIDIA Game Ready or Studio driver and verify `nvidia-smi.exe` works. |
| `Keep >= X GiB physical and >= Y GiB commit available` | Dynamic host memory safety guard (`VmGiB + 10 GiB` physical / `VmGiB + 12 GiB` commit) prevents host OOM or paging thrash. | Either free host memory, or re-initialize your VM with smaller RAM (e.g., `-MemoryMiB 16384` requires `>= 26 GiB` phys / `>= 28 GiB` commit). |
| `Check / Firmware validation marker invalid (... changed)` | You changed GPU UUID, NVIDIA driver version, `profile.json`, `manifest.txt`, or rebuilt `reims_vgpu_c.dll`. | Run **Firmware Self-Check** (`NVIDIA-Mode.cmd Check` then `NVIDIA-Mode.cmd Firmware`) to refresh the fingerprinted marker. |
| `STOP.txt` safety lock present (`SecurityLocked`) | Either a real hardware/driver fault (`WATCHDOG`, `nvlddmkm`, `WHEA`, `DEVICE_LOST`, PCIe replay) or a monitor exit/timeout occurred. | **Never blindly delete `STOP.txt`.** Open **Log Center** / `core\work\runs\<latest>\` and `guard-*.txt`, inspect the root cause (`stop_category` in `session-summary.json`), archive the evidence, and only remove `STOP.txt` after confirming hardware health. |
| `macOS has no sound` or Bluetooth headphones sound muffled | DirectSound buffer too small (`< 100 ms`), or Windows switched Bluetooth headset to HFP hands-free mode when microphone capture opened. | Ensure `audio_profile` is `balanced` or `stable` (`>= 120 ms` ring buffer) and keep `audio_input: false` (default) when using Bluetooth headphones. |
| `SVTransfer failed to bind 127.0.0.1:18090` | Another process or leftover service occupies port `18090`. | Change `drop_port` in `profile.json` / Manager Config, or stop the conflicting local listener. |
