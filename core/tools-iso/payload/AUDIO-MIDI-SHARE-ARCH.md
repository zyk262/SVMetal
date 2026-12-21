# SVMetal v0.7.9 — 音频、CoreAudio、USB/MIDI 与文件共享架构指南

## 一、音频架构与低延迟瓶颈实测分析

### 1. Windows QEMU 11.1.90 音频后端事实
- 本机预编译 QEMU 11.1.90 编译支持的音频后端仅包含：**`dsound`（DirectSound）**、`wav`、`none`（**未编译 `sdl` 与 `wasapi`**）。
- 推荐默认设备模型：**`virtio-sound`**（双独立 `virtio-sound-pci`：`addr=0x7` 纯输出流 + `addr=0x8` 纯输入流），由 macOS Tahoe 内置苹果签名驱动 `AppleVirtIOSound` 驱动，**零第三方 kext**，避免单设备双工时输出拉起输入的冲突。
- 备选原生免驱设备模型：
  - `usb-audio`（USB Audio Class 1.0，挂 `xhci.0`，macOS 原生 `AppleUSBAudio`）；
  - `hda`（`ich9-intel-hda` + `hda-duplex`）；
  - `hybrid`（双 `virtio-sound-pci` + `hda-output`，兼容基线配置）。

### 2. 三档缓冲预设与真实延迟瓶颈（64 / 128 / 256 / 512 samples）

| 档位 (`-AudioProfile`) | 缓冲 (`-AudioBuffer`) | 48kHz 单块理论 | 44.1kHz 单块理论 | 适用场景 |
|---|---:|---:|---:|---|
| `low-latency` | `128`（或实验 `64`） | 2.67 ms (1.33 ms) | 2.90 ms (1.45 ms) | MIDI 演奏与轻轨编曲 |
| `balanced`（默认） | `256` | 5.33 ms | 5.80 ms | Logic Pro 日常多轨编曲与混音 |
| `stable` | `512` | 10.67 ms | 11.61 ms | 重插件混音、母带与长时间零爆音回放 |

**重要技术瓶颈说明（绝不将理论块时间等同于真实端到端延迟）**：
- 宿主机 `svaudio_host.py` 实测 Windows WinMM/DirectSound 共享混音路径显示：即便请求 64/128 samples（理论 1.33/2.67 ms），Windows 共享混音器实际按约 **10 ms 硬件量子** 释放回调（平均回调间隔 ~9–13 ms，P95 ~30 ms），叠加 QEMU 定时器与 WHPX 虚拟中断后，虚拟声卡真实往返延迟难以达到 <5 ms 专业实时录音标准。
- **后续专业低延迟录音的两条终极路线**：
  1. **物理 USB Audio Class 专业声卡直通**（经 QEMU `usb-host` 直连 macOS 原生 `AppleUSBAudio` + CoreAudio，彻底绕开 Windows DirectSound 混音层）；
  2. 后续自行重编 Windows QEMU 时引入 **WASAPI 独占/低延迟共享事件驱动后端**。

## 二、USB 与 MIDI 方案（零驱动 RTP-MIDI + 严格白名单 USB 透传）

### 1. 推荐 MIDI 方案：Windows WinMM ↔ macOS 原生 CoreMIDI RTP-MIDI（RFC 6295）
- 启用方式：`.\Switch-Profile.ps1 -Network on -Midi on`
- 宿主 `svmidi_host.py` 仅监听 `127.0.0.1:5004/5005`，宿主环回实测均值延迟 **`12.6 μs`**、抖动 **`10.8 μs`**，支持 Note/CC/Pitch Bend/SysEx，**无需改 Windows USB 驱动、不抢占宿主 USB 键盘**。
- macOS 连接步骤（原生自带，零安装）：
  1. 打开 **应用程序 → 实用工具 → 音频 MIDI 设置**；
  2. 菜单栏 **窗口 → 显示 MIDI 工作室** → 双击 **网络** 图标；
  3. 在“目录”中点 `+` 添加主机 **`10.0.2.2`**，端口 **`5004`**，点击 **连接**；
  4. Logic Pro 将自动识别该 CoreMIDI 网络端口作为实时 MIDI 输入与输出。

### 2. 物理 USB 透传（USB Audio Class 声卡 / 实体 USB MIDI）
- 先只读运行 `development\v079\usb\Inspect-HostUsb.ps1` 查看 `VID:PID` 与安全策略（自动屏蔽键鼠、硬盘、集线器、USB4/TB4、显卡）。
- **待人工确认前置条件**：Windows 上 QEMU `usb-host`（libusb）需要目标 `VID:PID` 绑定 **WinUSB**（如通过 Zadig）或宿主安装 **UsbDk**。SVMetal 绝不自动安装驱动或更改设备绑定。确认就绪后通过 `.\Switch-Profile.ps1 -UsbPassthrough on -UsbWhitelist "xxxx:yyyy"` 显式放行。

## 三、Windows ↔ macOS 安全文件共享（纯本机 WebDAV + 只读 ISO 备用）

- 当前 Windows QEMU 未编译 `virtio-9p-pci` / `vhost-user-fs-pci`；为避免改动 Windows 系统 SMB 与防火墙，采用纯用户态本机沙箱 **WebDAV（RFC 4918）**。
- 启用方式：`.\Switch-Profile.ps1 -Network on -FileShare on`（默认共享目录：`development\v079\shared\`，仅绑定 `127.0.0.1:18080`）。
- macOS 挂载方式（二选一）：
  1. Finder 按 **`Cmd+K`** → 输入 **`http://10.0.2.2:18080`** → 以“客人”连接；
  2. 终端执行 `/Volumes/SVMETAL_TOOLS/share/svshare-mount.sh mount`（挂载至 `~/SVMetal-Share`），传输 Logic Pro `.logicx` 工程、WAV/AIFF/MP3、MIDI 与安装包。
- 离线备用方案：`-ToolsIso on` 挂载只读辅助光盘 `svmetal-tools-v079.iso`。
