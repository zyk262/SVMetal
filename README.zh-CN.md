# SVMetal

**面向 Windows 11 的 GPU 加速 macOS 虚拟化系统与原生图形化管理器（QEMU + WHPX + Reims vGPU + Metal2Vulkan + NVIDIA Vulkan）**

[![CI](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml/badge.svg)](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml)
[![Release Stage](https://img.shields.io/badge/Status-Alpha%20%2F%20Pre--Release-yellow)](docs/VERIFICATION-EVIDENCE.md)
[![Core Version](https://img.shields.io/badge/SVMetal_Core-v0.8.4.1--alpha.1-blue)](core/UPSTREAM-VERSIONS.json)
[![Manager Version](https://img.shields.io/badge/SVMetal_Manager-v0.2.6-brightgreen)](manager/README.md)
[![Manager License](https://img.shields.io/badge/Manager_License-MIT-green)](manager/LICENSE)
[![Patches License](https://img.shields.io/badge/Core_Patches-GPL--2.0%20%2F%20LGPL--3.0-orange)](THIRD_PARTY_LICENSES.md)

[English](README.md) | [简体中文](README.zh-CN.md) | [更新日志](CHANGELOG.md) | [安装与构建](docs/INSTALL-AND-BUILD.md) | [兼容性矩阵](docs/COMPATIBILITY.md) | [常见问题与排障](docs/FAQ-AND-TROUBLESHOOTING.md)

> **Alpha 定位与法律声明：**
> - **非开箱即用整包**：当前 Alpha 版本提供 SVMetal Manager、Core 编排脚本、Go 透明代理网关（`svnet_tproxy`）、上游最小源码补丁（`reims-vgpu`、`metal2vulkan`、`qemu-reims-vgpu`）与只读客体工具 ISO；用户需自行构建或准备上游 `qemu-reims-vgpu`、OVMF/OpenCore 固件与合法的 macOS 系统安装。
> - **不分发 Apple 专有资产**：SVMetal **绝不提供、托管、打包或分发**任何 macOS 安装镜像、虚拟磁盘、OpenCore/OVMF 固件二进制或 Apple SMC 密钥（OSK）。详见 [LEGAL-MACOS.md](LEGAL-MACOS.md)。
> - **QEMU 本地补丁声明**：`core/patches/qemu-reims-vgpu/0002..0003` 为 SVMetal 本地维护的音频稳定性补丁，严格遵守 QEMU 上游 `docs/devel/code-provenance.rst` 的 AI 代码政策，**未提交亦未获上游 QEMU 接受**；在此公开分发仅用于可复现构建。

---

## 1. 项目简介

**SVMetal** 采用**“一个项目、两个协同产品、内置客体增强组件”**架构，基于开源项目 [Reims vGPU](https://github.com/steelbrain/reims-vgpu)、[Metal2Vulkan](https://github.com/steelbrain/metal2vulkan) 与 [qemu-reims-vgpu](https://github.com/steelbrain/qemu-reims-vgpu)，面向 Windows 11（WHPX + NVIDIA Vulkan）提供可复现、安全隔离且易于日常维护的虚拟化方案：

1. **SVMetal Core（`core/`，当前版本 `v0.8.4.1`）**
   - 采用**上游固定 Commit + 可复现顺序补丁栈 + 自动构建脚本**组织方式，覆盖 `reims-vgpu`、`metal2vulkan` 与 `qemu-reims-vgpu` 音频补丁。
   - **音频稳定性专项（`studio` 档位，v0.8.4 + v0.8.4.1）**：
     - 400 ms DirectSound 环形缓冲 + 120 ms 安全预留 + 100..150 ms 平滑微调区间 + Windows **MMCSS（`Pro Audio`）** 音频线程优先级 + 原生 **32-bit Float（`f32`）** 输出（不支持端点自动回退 `s16`）+ **4 ms 恢复淡入** + 宿主机默认音频设备采样率自动匹配 + `AboveNormal` QEMU 进程优先级。
     - *诚实效果说明*：真实 macOS 实测表明，随机爆音次数与幅度已较早期版本明显下降（`gap=1` 欠载从 v0.8.3 的 159.1 分钟 210 次降至 v0.8.4 的 11.3 分钟 0 次及 v0.8.4.1 的 19.6 分钟 0 次），**但真实 macOS 下仍存在偶发轻微爆音，尚未彻底消除**。
   - **全局透明代理网关（`svnet_tproxy`，v0.8.3）**：
     - 可复现 Go 用户态 L2/L3 透明代理网关（`core/services/netproxy/`，基于 gVisor netstack），通过 QEMU `-netdev socket` 接入。
     - 透明接管客体全部外网 TCP、UDP/QUIC 与 DNS 流量并转发至宿主机本地 SOCKS5 代理（自动探测 v2rayN `10808` / Clash Verge Rev `7897` / Clash `7890`），无需配置 macOS 系统代理。
     - **断代理防直连（Fail-Closed）**：宿主机代理断开时立即阻断外网流量，代理恢复后自动恢复联网，同时始终保留 `10.0.2.2` 本地宿主通信（剪贴板、文件拖拽、Guest Agent、WebDAV、MIDI）。
   - **高分辨率显示与长时安全架构**：
     - 支持 `1280×720`、`1920×1080`、`2560×1440`、`2560×1600` 分辨率与 60Hz/120Hz 预设，客体渲染与宿主窗口 / Vulkan Swapchain 彻底解耦。
     - 普通权限（Medium Integrity `S-1-16-8192`）运行 QEMU/Reims，搭配独立管理员硬件监控（`Watch-NVIDIA.ps1` / `Ti.ps1`）；功率过高改为**非阻塞弹窗提醒（5 分钟冷却）**，温度过高（`>= max_temp_c`）、PCIe Replay、`WATCHDOG`、`nvlddmkm` / `WHEA` 仍严格写入硬保护锁 `STOP.txt`。
     - Modern Standby (S0ix) 宿主防待机守卫、Windows 事件日志 `EventRecordID` 增量游标、15 秒单调心跳、实时 PID 校验与非硬件异常 25 秒 `GRACEFUL_ACPI` 优雅关机。
2. **SVMetal Manager（`manager/`，当前版本 `v0.2.6` · 独立 MIT 许可）**
   - 原生 Windows **C# WPF（.NET Framework 4.8）** 桌面虚拟机管理系统（13 个导航页、深浅主题、175% DPI 适配、系统托盘）。
   - 新增「网络管理」全局代理开关与实时状态、「音频诊断」麦克风输入开关与 CoreAudio 采集电平表、「虚拟机配置」`studio`/`f32`/自动采样率/`above_normal` 选项及「日志中心」`netproxy.log` 支持。
   - 内置**统一 macOS 客体增强中心**与只读辅助 ISO（`svmetal-tools-v0841.iso`），包含 **`svguest-agent.pl v0.2.3`**（以 `/bin/ps` 替换 `/usr/bin/top`，彻底规避 WHPX 下 macOS Tahoe XNU `_phys_attribute_test` 内核崩溃）。

---

## 2. 系统架构

```text
+-------------------------------------------------------------------+
|  SVMetal Manager v0.2.6 (C# WPF .NET 4.8 · MIT · 普通权限)         |
|  13 页图形界面 · 全局代理开关 · 麦克风控制 · 实时监控 · 日志中心    |
|  统一客体管理中心 (127.0.0.1:18095，令牌鉴权 + 命令白名单)           |
+-------------------------------+-----------------------------------+
                                | 启动编排 / QMP / JSON / 共享日志读取
+-------------------------------v-----------------------------------+
|  SVMetal Core v0.8.4.1 (编排层 MIT + 上游补丁 GPL-2.0/LGPL-3.0)    |
|  +---------------------------+  +-------------------------------+ |
|  | Standard-NVIDIA / watch.py|  | Watch-NVIDIA.ps1 (独立管理员)  | |
|  | Medium Integrity 隔离令牌  |  | EventRecordID 增量事件监控     | |
|  | Modern Standby 防待机守卫  |  | 温度/PCIe/WATCHDOG 硬保护锁    | |
|  | 15s 单调心跳 + ACPI 宽限期 |  | 功耗过高弹窗提醒（不锁机）      | |
|  +-------------+-------------+  +---------------+---------------+ |
|                |                                |                 |
|  +-------------v--------------------------------v---------------+ |
|  | QEMU (音频补丁 0001..0003) + WHPX + Reims vGPU + Metal2Vulkan | |
|  | NVIDIA Vulkan ICD · svnet_tproxy (Go gVisor) · DirectSound   | |
|  | 环回辅助服务：SVClip · SVTransfer · SVShare · SVMIDI          | |
|  +-----------------------------+--------------------------------+ |
+--------------------------------|----------------------------------+
                                 | virtio-net / virtio-snd / 虚拟串口
+--------------------------------v----------------------------------+
|  macOS 客体（用户自行合法安装）                                     |
|  Metal 3 · AppleVirtIOSound · svguest-agent.pl v0.2.3 (零 CLT)   |
+-------------------------------------------------------------------+
```

### SVMetal Manager 界面预览（脱敏截图）

| 概览与生命周期控制 | 统一客体增强管理 | 三层实时遥测监控 |
|---|---|---|
| ![SVMetal Manager 概览](docs/images/manager-overview.png) | ![SVMetal Manager 客体增强](docs/images/manager-guest-enhancements.png) | ![SVMetal Manager 实时监控](docs/images/manager-monitor.png) |

---

## 3. 诚实测试与验收状态

本项目严格区分**云端 CI 自动化检查**、**宿主机模拟/单元验证**与**真实 macOS 实机验收**，绝不夸大未验证能力：

| 功能模块 | GitHub Actions CI | 宿主机 / 模拟 | 真实 macOS 实机表现（RTX 5060 Ti） | 说明 |
|---|---|---|---|---|
| **静态审计、三仓库补丁栈与全组件编译** | **通过** | **通过** | — | 顺序校验 `reims-vgpu`、`metal2vulkan`、`qemu-reims-vgpu`（`0001..0003`）补丁，编译 `reims_vgpu_c.dll`、`svnet_tproxy.exe`、`SVMetalManager.exe v0.2.6` 与 `svmetal-tools-v0841.iso`。 |
| **音频稳定性（`studio` / `f32` / MMCSS / 4 ms 淡入 / 自动采样率）** | 单元测试通过 | **通过**（v0.8.4 30 分钟 WASAPI 环回压测 + v0.8.4.1 22/22 C 单元测试） | **明显改善，仍有偶发轻微爆音** | 本地 `v0.8.4.1` 实机（19.6 分钟）：`dsound_gaps = 0`、原生 `f32`、`audio_timer_delayed` 最大 18 ms；人工听辨确认爆音次数和幅度明显下降，**但尚未达到完全零爆音**。 |
| **全局透明代理（`svnet_tproxy`，TCP/UDP/DNS，断代理阻断）** | **通过**（`go test` 离线模拟） | **通过** | **已通过**（本地 v0.8.3–v0.8.4.1 实机） | 覆盖 TCP/UDP/DNS、断代理防直连，且 `10.0.2.2` 本地服务不受影响。 |
| **客体代理 `v0.2.3`（`ps` 替代 `top` 修复内核崩溃）** | **通过**（`perl -c` + `--self-test`） | **通过**（`--hub-self-test`） | **已通过**（本地 v0.8.3–v0.8.4.1 实机） | 消除 WHPX 下 `/usr/bin/top` 触发的 XNU `_phys_attribute_test` page fault。 |
| **高刷显示（`2560×1600 @ 120Hz`）、剪贴板、文件拖拽、锁屏存活与正常关机** | **通过** | **通过** | **已通过**（`v0.8.2-alpha.2` 公开重编与本地 `v0.8.4.1`） | 公开版 `v0.8.4.1-alpha.1` 独立目录长时实机耐力测试仍待用户人工验收。 |
| **CoreMIDI / 超低延迟音频 / Logic Pro 兼容性** | 未测试 | 仅宿主协议测试 | **尚未实机验收** | **当前为 Alpha / Pre-Release，不宣称 Logic Pro 已兼容。** |

详见 [docs/VERIFICATION-EVIDENCE.md](docs/VERIFICATION-EVIDENCE.md)、[docs/COMPATIBILITY.md](docs/COMPATIBILITY.md) 与 [docs/RELEASE-NOTES-v0.8.4.1-alpha.1.md](docs/RELEASE-NOTES-v0.8.4.1-alpha.1.md)。

---

## 4. 硬件与软件环境要求

- **操作系统**：Windows 11（64 位），已启用 **Windows 虚拟机监控程序平台（WHPX）**。
- **处理器**：支持硬件虚拟化的现代 x86_64 CPU（默认分配 8 核）。
- **内存**：建议宿主机 ≥ 32 GB（32 GiB 虚拟机建议 ≥ 64 GB）；按配置内存动态计算安全门槛（`VmGiB + 10 GiB` 物理内存 / `VmGiB + 12 GiB` 提交内存）。
- **显卡**：**支持 Vulkan 的 NVIDIA 独立显卡**（已在 **NVIDIA GeForce RTX 5060 Ti** 雷电 4 外接显卡验证）。**AMD Radeon 8060S** 存在 `WATCHDOG 0x141` 掉卡问题（`reims-vgpu#309`），暂不支持。
- **全新 Windows 环境构建依赖**：
  - Git for Windows、Python 3.10+（仅标准库）
  - Visual Studio 2022 或 Build Tools（Roslyn `csc.exe`，.NET Framework 4.8）
  - Go 1.23+（可选：用于源码编译 `svnet_tproxy.exe`；Core 发布包亦随附由公开源码编译的 `svnet_tproxy.exe`）
  - Rust（`rustup`）与 MSYS2 MINGW64（用于从上游固定提交编译 `reims_vgpu_c.dll` 与应用音频补丁后的 `qemu-system-x86_64.exe`）

---

## 5. 全新 Windows 机器快速部署

完整步骤见 [docs/INSTALL-AND-BUILD.md](docs/INSTALL-AND-BUILD.md)：

```powershell
# 1. 克隆仓库
git clone https://github.com/zyk262/SVMetal.git
cd SVMetal

# 2. 自动检测 Windows 环境、WHPX、NVIDIA 显卡、内存与构建依赖
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CheckOnly

# 3. 一站式编译与本地配置（编译 Manager v0.2.6、工具 ISO v0841、如已安装 Go 则编译 svnet_tproxy.exe，并交互锁定 GPU UUID）
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CreateShortcuts

# 4. 拉取固定上游提交、顺序验证并应用补丁、编译 reims_vgpu_c.dll
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1

# 5. （在 MSYS2 MINGW64 中）编译含音频补丁栈（0001..0003）的 qemu-system-x86_64.exe
#    bash core/scripts/Build-QemuAudio.sh --reims-lib-dir <reims_release_dir>

# 6. 运行 Core 自动化回归测试（不会自动启动真实 macOS）
python -X utf8 .\core\tests\test_v082_stability_guard.py
python -X utf8 .\core\tests\test_v083_watch_display_regex.py
python -X utf8 .\core\tests\test_v0841_audio_and_guard.py
```

---

## 6. 已知问题与限制

- **偶发轻微音频爆音仍未彻底消除**：`v0.8.4.1` 显著减少了爆音频率与幅度，但真实 macOS 下仍有偶发轻微爆音，后续将继续排查。
- **不打包第三方 QEMU / MSYS2 二进制**：为严格遵守 GPL-2.0 / LGPL-3.0 完整对应源码（CCS）分发义务，本仓库仅提供上游固定 Commit、源码补丁与构建脚本，不直接上传 `qemu-system-x86_64.exe` 与 MSYS2 DLL。
- **AMD Radeon 8060S 暂不支持**：因 `WATCHDOG 0x141` 驱动重置问题未根治（`reims-vgpu#309`）。
- **Logic Pro 尚未验收**：Logic Pro 及多轨音乐制作工作流尚未完成实机测试。

---

## 7. AI 辅助开发声明

SVMetal 采用**人工主导架构决策、安全边界与真实 macOS 硬件验收 + AI 编程助手辅助实现与测试自动化**的协作模式开发。向上游反馈严格遵守各仓库政策（例如绝不向 `qemu-reims-vgpu` 提交 AI 生成的 C 补丁，仅在 `steelbrain/reims-vgpu` 的 `#308`、`#222`、`#338` 分享实测遥测与技术建议）。

## 8. 上游致谢与开源许可

- **[Reims vGPU](https://github.com/steelbrain/reims-vgpu)**（`GPL-2.0-or-later OR LGPL-3.0-or-later`）
- **[Metal2Vulkan](https://github.com/steelbrain/metal2vulkan)**（`GPL-2.0-or-later OR LGPL-3.0-or-later`）
- **[QEMU (`qemu-reims-vgpu`)](https://github.com/steelbrain/qemu-reims-vgpu)**（`GPL-2.0-only`；`audio/dsoundaudio.c` MIT）
- **[gVisor netstack](https://github.com/google/gvisor)**（`Apache-2.0`）、**[SDL3](https://github.com/libsdl-org/SDL)**（`Zlib`）、**[OpenCore](https://github.com/acidanthera/OpenCorePkg)**（`BSD-3-Clause`）、**[OVMF / EDK II](https://github.com/tianocore/edk2)**（`BSD-2-Clause-Patent`）

- **SVMetal Manager 与 SVMetal 原创代码**：[MIT License](LICENSE)
- **上游源码补丁（`core/patches/`）**：沿用对应上游许可证（详见 [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md)）
- **完整版权声明与法律边界**：[NOTICE](NOTICE) · [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) · [LEGAL-MACOS.md](LEGAL-MACOS.md)
