# SVMetal

**面向 Windows 11 的 GPU 加速 macOS 虚拟化系统与原生图形化管理器（QEMU + WHPX + Reims vGPU + Metal2Vulkan + NVIDIA Vulkan）**

[![CI](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml/badge.svg)](https://github.com/zyk262/SVMetal/actions/workflows/ci.yml)
[![Release Stage](https://img.shields.io/badge/Status-Alpha%20%2F%20Pre--Release-yellow)](docs/VERIFICATION-EVIDENCE.md)
[![Core Version](https://img.shields.io/badge/SVMetal_Core-v0.8.2--alpha.2-blue)](core/UPSTREAM-VERSIONS.json)
[![Manager Version](https://img.shields.io/badge/SVMetal_Manager-v0.2.4-brightgreen)](manager/README.md)
[![Manager License](https://img.shields.io/badge/Manager_License-MIT-green)](manager/LICENSE)
[![Patches License](https://img.shields.io/badge/Core_Patches-GPL--2.0--or--later%20OR%20LGPL--3.0--or--later-orange)](core/patches/LICENSE)

[English](README.md) | [简体中文](README.zh-CN.md) | [安装与构建](docs/INSTALL-AND-BUILD.md) | [兼容性矩阵](docs/COMPATIBILITY.md) | [常见问题与排障](docs/FAQ-AND-TROUBLESHOOTING.md)

> **Alpha 定位与法律声明：**
> - **非开箱即用整包**：当前 Alpha 版本仅提供 SVMetal Manager、Core 编排脚本、上游最小源码补丁与客体工具 ISO；用户需自行构建或准备上游 `qemu-reims-vgpu`、OVMF/OpenCore 固件与合法的 macOS 系统安装。
> - **不分发 Apple 专有资产**：SVMetal **绝不提供、托管、打包或分发**任何 macOS 安装镜像、虚拟磁盘、OpenCore/OVMF 固件二进制或 Apple SMC 密钥（OSK）。详见 [LEGAL-MACOS.md](LEGAL-MACOS.md)。

---

## 1. 项目简介

**SVMetal** 采用**“一个项目、两个协同产品、内置客体增强组件”**架构，基于开源项目 [Reims vGPU](https://github.com/steelbrain/reims-vgpu)、[Metal2Vulkan](https://github.com/steelbrain/metal2vulkan) 与 [qemu-reims-vgpu](https://github.com/steelbrain/qemu-reims-vgpu)，提供可复现、安全隔离且易于日常维护的 Windows 11 虚拟化体验：

1. **SVMetal Core（`core/`，当前版本 `v0.8.2`）**
   - 采用**上游固定 Commit + 最小可复现源码补丁 + 自动构建脚本**组织方式，不冗余提交上游全量源码或编译缓存。
   - **高分辨率与高刷新率支持**：支持 `1280×720`、`1920×1080`、`2560×1440`、`2560×1600` 分辨率，60Hz/120Hz 刷新率预设，并将客体渲染尺寸与 Windows 宿主窗口 / Vulkan Swapchain 彻底解耦。
   - **长时稳定性与硬件安全架构**：
     - 普通权限（Medium Integrity `S-1-16-8192`）运行 QEMU/Reims，搭配独立管理员控制台硬件监控（标准 UAC，不绕过安全策略）。
     - 进程级 NVIDIA Vulkan ICD 隔离（`VK_DRIVER_FILES`）与显式 GPU UUID 锁定（本地生成 `core/config/gpu.json`，不硬编码个人设备）。
     - **Modern Standby (S0ix) 宿主防待机守卫**（`power_guard.py`）：虚拟机运行期间阻止 Windows 自动睡眠，同时允许正常息屏与锁屏，正常退出或异常终止后内核自动恢复电源状态。
     - **Windows 事件日志增量游标扫描**（`EventRecordID > cursor`，恒定 ~47–95 ms 耗时）+ **15 秒单调时钟心跳** + **实时 PID 存活校验** + **FileShare.ReadWrite 并发读写保护**。
     - **分级停机策略**：真实硬件/驱动故障（`WATCHDOG`、`nvlddmkm`、`WHEA`、`ERROR_DEVICE_LOST`、PCIe Replay）立即触发 `EMERGENCY_HALT`；非硬件监控异常优先走 25 秒 `GRACEFUL_ACPI` 安全关机以降低磁盘损坏风险。
   - **宿主本地增强服务**：规避 DirectSound 小缓冲无声（强制 `>= 120 ms` 环形缓冲）、零 Xcode CLT 双向文本剪贴板（`SVClip`）、带 SHA-256 校验与进度窗的宿主→客体文件/文件夹拖拽（`SVTransfer`）、按需开启的 WebDAV 共享文件夹（`SVShare`）及 RTP-MIDI 桥接（`SVMIDI`）。
2. **SVMetal Manager（`manager/`，当前版本 `v0.2.4` · 独立 MIT 许可）**
   - 原生 Windows **C# WPF（.NET Framework 4.8）** 桌面虚拟机管理系统，包含 13 个功能页面（概览、配置、客体增强、实时监控、图形诊断、音频诊断、网络管理、文件传输、磁盘管理、版本管理、日志中心、安全中心、系统设置），支持深浅主题、175% 高 DPI 与系统托盘。
   - 内置**统一 macOS 客体增强中心**（`manager/guest-agent/` + 可复现只读辅助 ISO），支持本地环回令牌鉴权（`127.0.0.1:18095`）、严格命令白名单（无任意远程 Shell 执行）、Finder 图形化一键安装及真实 macOS 遥测。
   - 统一日用虚拟磁盘池管理：Core 版本升级无需重复复制数十 GB 虚拟磁盘。

---

## 2. 系统架构

```text
+-------------------------------------------------------------------+
|  SVMetal Manager v0.2.4 (C# WPF .NET 4.8 · MIT · 普通权限)         |
|  13 页图形界面 · 实时监控 · 日志中心 · 安全中心 · 磁盘池管理         |
|  统一客体管理中心 (127.0.0.1:18095，令牌鉴权 + 命令白名单)           |
+-------------------------------+-----------------------------------+
                                | 启动编排 / QMP / JSON / 共享日志读取
+-------------------------------v-----------------------------------+
|  SVMetal Core v0.8.2 (编排层 MIT + 上游补丁 GPL-2.0/LGPL-3.0)      |
|  +---------------------------+  +-------------------------------+ |
|  | Standard-NVIDIA / watch.py|  | Watch-NVIDIA.ps1 (独立管理员)  | |
|  | Medium Integrity 隔离令牌  |  | EventRecordID 增量事件监控     | |
|  | Modern Standby 防待机守卫  |  | NVML 温度/功耗/PCIe Replay     | |
|  | 15s 单调心跳 + ACPI 宽限期 |  | WATCHDOG .dmp 新增检测         | |
|  +-------------+-------------+  +---------------+---------------+ |
|                |                                |                 |
|  +-------------v--------------------------------v---------------+ |
|  | QEMU + WHPX + Reims vGPU + Metal2Vulkan + NVIDIA Vulkan ICD  | |
|  | 环回辅助服务：SVClip · SVTransfer · SVShare · SVMIDI          | |
|  +-----------------------------+--------------------------------+ |
+--------------------------------|----------------------------------+
                                 | virtio-net / virtio-snd / 虚拟串口
+--------------------------------v----------------------------------+
|  macOS 客体（用户自行合法安装）                                     |
|  Metal 3 · AppleVirtIOSound · 统一 Perl 客体代理（零 Xcode CLT）   |
+-------------------------------------------------------------------+
```

### SVMetal Manager 界面预览（v0.2.4 · 脱敏截图）

| 概览与生命周期控制 | 统一客体增强管理 | 三层实时遥测监控 |
|---|---|---|
| ![SVMetal Manager 概览](docs/images/manager-overview.png) | ![SVMetal Manager 客体增强](docs/images/manager-guest-enhancements.png) | ![SVMetal Manager 实时监控](docs/images/manager-monitor.png) |

---

## 3. 诚实测试与验收状态（严格区分 CI、模拟、公开版 Alpha.2 实机与内部研发历史参考）

本项目严格区分**云端 CI 自动化检查**、**宿主机模拟测试**、**公开源码独立重编版（`v0.8.2-alpha.2`）真实 macOS 验收**与**早期内部研发版历史参考数据**，**绝不将内部研发版的 2 小时稳定性成绩归属于 `v0.8.2-alpha.2`**，亦不虚报未验证能力：

| 功能模块 | GitHub Actions CI | 宿主机 / 模拟 | 公开版 `v0.8.2-alpha.2` 独立重编实机验收 | 说明 |
|---|---|---|---|---|
| **独立源码构建、补丁栈 (`0001`–`0003`)、隐私与 BOM 扫描** | **4/4 全绿** | **通过** | **已通过** | 从公开 PR #1 源码零复用独立编译 `reims_vgpu_c.dll`、`SVMetalManager.exe` 与 `svmetal-tools-v082.iso`，成功开机进入真实 macOS 桌面。 |
| **高分辨率与显示交互**（`2560×1600 @ 120Hz`、窗口/全屏/缩放、Manager 监控） | 补丁与构建检查 | **通过** | **已通过**（RTX 5060 Ti） | 公开版实机会话实测 `2560×1600 @ 120Hz`、`MAILBOX` 峰值 **`120.2 FPS`**（客体新帧 / 宿主去重）、呈现 `11,400+` 帧、`72,757` 次 Metal-to-Vulkan 完成回调（`p99 0.057 ms`）。*注：客体“系统信息”界面的 **Metal 3** 标识人工核对本轮尚未确认，继续标为**未验证**。* |
| **音频输出**（VirtIO Sound + DirectSound `>= 120 ms` 缓冲） | 语法与参数检查 | **通过** | **已通过** | 公开版实机验证 48 kHz 立体声输出正常（`35,664 B` 缓冲、`51` 次提交、`dsound_gaps = 0`、`dsound_errors = 0`）；音频输入默认关闭以防蓝牙 HFP 降级。 |
| **网络、代理、双向剪贴板 (`SVClip`) 与文件/文件夹拖拽 (`SVTransfer`)** | **通过**（`test_svtransfer_e2e.py --ci` + Tools ISO） | **通过** | **已通过** | 公开版实机验证 NAT 与代理正常、双向剪贴板正常（日志确认 `win->mac` 与 `mac->win` 且无正文泄露）、单文件/多文件及文件夹拖拽正常。 |
| **Core 稳定性守卫、锁屏/息屏存活与正常关机** | **12/12 通过** | **12/12 通过**（含 Python 3.10+） | **短时已通过（4 分 52 秒）；长时未验证** | 公开版实机会话运行 `291.86 s`：锁屏/息屏后运行正常、正常关机（`exit=0`, `guest-shutdown`）、NVML 297 次采样（`28–38°C`，最高功耗 `36.05 W`，最高显存 `1,816 MiB`，`PCIe Replay = 0`，`0` 掉卡，`0` 新增 WATCHDOG，`0` 误锁）。**30/60/120 分钟连续稳定、长期零掉卡与关机后再次启动在公开版上尚未验证**（内部研发 `v0.8.2` 曾连续运行 2 小时 08 分，仅作历史参考，不计入 Alpha.2 成绩）。 |
| **统一客体增强代理连接与 OTA 更新** | **通过**（`--hub-self-test`） | **通过** | **尚未在 Alpha.2 验证** | Manager 已正常拉起 `127.0.0.1:18095` 客体中心，但本轮未在公开版真机中验证代理配对与更新流程。 |
| **CoreMIDI / 专业低延迟音频 / Logic Pro 兼容性** | 未测试 | 仅宿主协议测试 | **尚未实机验收** | **当前为 Alpha / Pre-Release，不宣称 Logic Pro 已兼容或满足专业低延迟制作**，将作为下一阶段 Core `v0.9.0` + Manager `v0.3.0` 专项推进。 |

详见 [docs/VERIFICATION-EVIDENCE.md](docs/VERIFICATION-EVIDENCE.md)、[docs/COMPATIBILITY.md](docs/COMPATIBILITY.md) 与 [docs/RELEASE-NOTES-v0.8.2-alpha.2.md](docs/RELEASE-NOTES-v0.8.2-alpha.2.md)。

---

## 4. 硬件与软件环境要求

- **操作系统**：Windows 11（64 位），已启用 **Windows 虚拟机监控程序平台（WHPX）**。
- **处理器**：支持硬件虚拟化的现代 x86_64 CPU（默认分配 8 核）。
- **内存**：建议宿主机 ≥ 32 GB（32 GiB 虚拟机配置建议 ≥ 64 GB）；启动预检按实际分配的虚拟机内存动态计算安全余量（`VmGiB + 10 GiB` 可用物理内存 / `VmGiB + 12 GiB` 可用提交内存，例如 16 GiB 虚拟机要求 26/28 GiB，32 GiB 虚拟机要求 42/44 GiB）。
- **显卡**：**支持 Vulkan 的 NVIDIA 独立显卡**（已在 **NVIDIA GeForce RTX 5060 Ti** 雷电 4 外接显卡上验证通过）。
  - *已知硬件限制*：**AMD Radeon 8060S**（RDNA 3.5 核显）存在 Windows `WATCHDOG 0x141` / `VK_ERROR_DEVICE_LOST` 掉卡问题（已向上游提交诊断报告 `steelbrain/reims-vgpu#309`）；Lavapipe 软件渲染仅作应急恢复参考。
- **全新 Windows 环境构建依赖**：
  - Git for Windows
  - Python 3.10+（仅使用标准库，零第三方 pip 依赖）
  - Visual Studio 2022 或 Build Tools（含 Roslyn `csc.exe`，目标框架为 Windows 内置 .NET Framework 4.8）
  - Rust 工具链（`rustup`）与 MSYS2（用于从上游固定提交构建 `reims_vgpu_c.dll` 与 `qemu-reims-vgpu`）

---

## 5. 全新 Windows 机器快速部署

完整步骤见 [docs/INSTALL-AND-BUILD.md](docs/INSTALL-AND-BUILD.md)：

```powershell
# 1. 克隆仓库
git clone https://github.com/zyk262/SVMetal.git
cd SVMetal

# 2. 自动检测 Windows 环境、WHPX、NVIDIA 显卡、内存与构建依赖
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CheckOnly

# 3. 一站式编译与本地配置（自动编译 Manager v0.2.4、构建工具 ISO、交互选择并锁定本机 GPU UUID）
powershell -ExecutionPolicy Bypass -File .\scripts\Setup-SVMetal.ps1 -CreateShortcuts

# 4. （可选）拉取固定上游提交、应用干净补丁并编译 reims_vgpu_c.dll
powershell -ExecutionPolicy Bypass -File .\core\scripts\Build-SVMetalCore.ps1

# 5. 运行 Core 稳定性回归测试（不会自动启动真实 macOS）
python -X utf8 .\core\tests\test_v082_stability_guard.py
```

---

## 6. 已知问题与限制

- **不打包第三方 QEMU / MSYS2 二进制**：为严格遵守 GPL-2.0 / LGPL-3.0 完整对应源码（CCS）分发义务，本仓库仅提供上游固定 Commit、源码补丁与构建脚本，不直接打包上传 `qemu-system-x86_64.exe` 及约 85 个 MSYS2 运行时 DLL。
- **AMD Radeon 8060S 暂不支持**：因 `WATCHDOG 0x141` 驱动重置问题未根治，不建议作为渲染后端。
- **DirectSound 最小缓冲限制**：上游 QEMU DirectSound 后端在缓冲小于 ~100 ms 时会出现静默死锁（已上报 `reims-vgpu#308`）；SVMetal 自动强制 `>= 120 ms` 缓冲以保证稳定出声，但尚未实现专业级超低延迟 WASAPI 独占音频。
- **Logic Pro 尚未验收**：Logic Pro 及多轨音频制作工作流尚未完成实机测试。

---

## 7. AI 辅助开发声明

SVMetal 采用**人工主导架构决策、安全边界与真实 macOS 硬件验收 + AI 编程助手辅助实现与测试自动化**的协作模式开发。仓库中报告的全部编译、自动化测试与硬件运行数据均基于真实本机实测与原始日志。向上游开源项目反馈修复时严格遵守各上游仓库的 AI 贡献政策（例如绝不向 `qemu-reims-vgpu` 提交 AI 生成的 C 代码补丁）。

## 8. 上游致谢与开源许可

衷心感谢以下开源项目与贡献者：
- **[Reims vGPU](https://github.com/steelbrain/reims-vgpu)**（`GPL-2.0-or-later OR LGPL-3.0-or-later`）
- **[Metal2Vulkan](https://github.com/steelbrain/metal2vulkan)**（`GPL-2.0-or-later OR LGPL-3.0-or-later`）
- **[QEMU (`qemu-reims-vgpu`)](https://github.com/steelbrain/qemu-reims-vgpu)**（`GPL-2.0-only`）
- **[SDL3](https://github.com/libsdl-org/SDL)**（`Zlib`）、**[OpenCore](https://github.com/acidanthera/OpenCorePkg)**（`BSD-3-Clause`）、**[OVMF / EDK II](https://github.com/tianocore/edk2)**（`BSD-2-Clause-Patent`）

SVMetal 已将研发中具通用价值的修复与实测证据回馈上游社区（`metal2vulkan#109`、`#110`、`reims-vgpu#308`、`#309`、`#310` 及 `#252`）。

- **SVMetal Manager 与 SVMetal 原创代码**：[MIT License](LICENSE)
- **上游源码补丁（`core/patches/`）**：[GPL-2.0-or-later OR LGPL-3.0-or-later](core/patches/LICENSE)
- **完整第三方许可与版权声明**：[NOTICE](NOTICE) · [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md) · [LEGAL-MACOS.md](LEGAL-MACOS.md)
