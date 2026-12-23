using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.UI.Pages
{
    public class ConfigPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBox _tbCpu, _tbMem, _tbDebounce, _tbMidiPort, _tbSharePort, _tbDropPort, _tbUsbWhite;
        private readonly ComboBox _cbRes, _cbRefresh, _cbWindowMode, _cbScale, _cbNic, _cbAudioBackend, _cbAudioDev, _cbAudioProf, _cbAudioFmt, _cbAudioRate, _cbAudioBuf, _cbQemuPrio, _cbDropTarget;
        private readonly CheckBox _ckClip, _ckNet, _ckGlobalProxy, _ckIso, _ckAudio, _ckAudioAutoRate, _ckAudioIn, _ckAudioDiag, _ckMidi, _ckShare, _ckDrop, _ckDropUi, _ckGuestAgent, _ckUsb;
        private readonly TextBlock _lblCapabilityNote;
        private readonly TextBlock _lblRunningHint;

        public ConfigPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("虚拟机配置",
                "同步管理 Core v0.8.0 及历史版本真实支持的配置项（严格区分只读、关机修改与实验性模式，绝不伪造动态能力）"));

            // Presets Card (6 Core v0.8.0 Display Presets + Role Presets)
            var presetSp = new StackPanel();
            presetSp.Children.Add(UiHelpers.SectionTitle("显示性能预设与快捷配置（尚未通过真实 macOS 验收的模式均标记 [实验性]）"));
            var dispBtns = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            dispBtns.Children.Add(UiHelpers.ActionButton("🛡 安全 720p 60Hz", () => ApplyDisplayPreset("safe-720p60")));
            dispBtns.Children.Add(UiHelpers.ActionButton("🖥 标准 1080p 60Hz", () => ApplyDisplayPreset("std-1080p60")));
            dispBtns.Children.Add(UiHelpers.ActionButton("✨ 高清 1440p 60Hz [实验性]", () => ApplyDisplayPreset("hd-1440p60")));
            dispBtns.Children.Add(UiHelpers.ActionButton("⚡ 高刷 1440p 120Hz [实验性]", () => ApplyDisplayPreset("hr-1440p120")));
            dispBtns.Children.Add(UiHelpers.ActionButton("🖥 原生 1600p 60Hz [实验性]", () => ApplyDisplayPreset("native-1600p60")));
            dispBtns.Children.Add(UiHelpers.ActionButton("🚀 原生高刷 1600p 120Hz [实验性]", () => ApplyDisplayPreset("native-1600p120")));
            presetSp.Children.Add(dispBtns);

            var pBtns = new WrapPanel();
            pBtns.Children.Add(UiHelpers.ActionButton("📋 场景：日常桌面 (1080p+网络+音频+剪贴板+拖拽)", () => ApplyRolePreset("DailyDesktop")));
            pBtns.Children.Add(UiHelpers.ActionButton("🎹 场景：音乐制作 (1080p+音频+MIDI+共享)", () => ApplyRolePreset("MusicStudio")));
            pBtns.Children.Add(UiHelpers.ActionButton("💾 保存至 Core profile.json", OnSave, primary: true));
            pBtns.Children.Add(UiHelpers.ActionButton("↩ 一键恢复 720p 60Hz 安全回退", OnReset720p, danger: true));
            presetSp.Children.Add(pBtns);

            _lblCapabilityNote = UiHelpers.MutedText("", 11.5);
            _lblCapabilityNote.Margin = new Thickness(0, 6, 0, 0);
            _lblRunningHint = UiHelpers.MutedText("", 11.5);
            _lblRunningHint.Margin = new Thickness(0, 3, 0, 0);
            presetSp.Children.Add(_lblCapabilityNote);
            presetSp.Children.Add(_lblRunningHint);
            root.Children.Add(UiHelpers.Card(presetSp));

            // Hardware & Display Card
            var disp = new StackPanel();
            disp.Children.Add(UiHelpers.SectionTitle("计算与高刷显示配置（CPU/内存为只读，分辨率/刷新率修改需关机重启生效，管理器绝不擅自重启）"));
            _tbCpu = UiHelpers.StyledTextBox("8 核", readOnly: true);
            _tbMem = UiHelpers.StyledTextBox("32768 MiB (32 GiB)", readOnly: true);
            _cbRes = UiHelpers.StyledCombo("1280x720", "1920x1080", "2560x1440", "2560x1600");
            _cbRefresh = UiHelpers.StyledCombo("60 Hz", "120 Hz [实验性 · 仅 Core v0.8.0+]");
            _cbWindowMode = UiHelpers.StyledCombo("windowed (可自由缩放/最大化)", "fullscreen (原生 2560x1600 全屏)");
            _cbScale = UiHelpers.StyledCombo("1 (标准)", "2 (HiDPI，仅 2560x1440 / 2560x1600 有效)");
            _tbDebounce = UiHelpers.StyledTextBox("40");
            disp.Children.Add(UiHelpers.KeyValueRow("虚拟 CPU [只读]", _tbCpu, "当前 Core 固定于 args.json，不支持动态热调整"));
            disp.Children.Add(UiHelpers.KeyValueRow("虚拟机内存 [只读]", _tbMem, "固定 32 GiB（匹配 42/44 GiB 宿主安全门槛）"));
            disp.Children.Add(UiHelpers.KeyValueRow("客体真实分辨率 [关机修改]", _cbRes, "宿主屏幕原生 2560x1600 @120Hz；区分客体真实渲染与窗口放大"));
            disp.Children.Add(UiHelpers.KeyValueRow("目标刷新率 [关机修改]", _cbRefresh, "120Hz 解禁全链路显示模式与 8.33ms VBLANK（待真实 macOS 验收）"));
            disp.Children.Add(UiHelpers.KeyValueRow("窗口/全屏模式 [关机修改]", _cbWindowMode, "运行时亦可按 Ctrl+Alt+F11 切换全屏"));
            disp.Children.Add(UiHelpers.KeyValueRow("HiDPI Scale [关机修改]", _cbScale, "2560x1600 原生屏幕推荐 Scale=2（匹配宿主 175% DPI 观感）"));
            disp.Children.Add(UiHelpers.KeyValueRow("窗口缩放防抖 (ms) [关机修改]", _tbDebounce, "0–500 ms，默认 40 ms"));
            root.Children.Add(UiHelpers.Card(disp));

            // Network, Clipboard, ISO, Drag-Drop, WebDAV, Guest Agent
            var io = new StackPanel();
            io.Children.Add(UiHelpers.SectionTitle("网络、剪贴板、文件拖拽、客体代理与辅助镜像 [关机修改]"));
            _ckNet = MakeCheck("启用 QEMU 用户态 NAT 网络（关闭时严格 -nic none）");
            _ckGlobalProxy = MakeCheck("启用全局透明代理（全部外网 TCP/UDP/DNS 走宿主机 v2rayN / Clash，断代理自动阻断）");
            _cbNic = UiHelpers.StyledCombo("virtio-net-pci", "vmxnet3", "e1000-82545em");
            _ckClip = MakeCheck("启用 Windows <-> macOS 双向纯文本剪贴板 (usb-serial, 已含 hotfix.1)");
            _ckIso = MakeCheck("挂载只读客体辅助工具 ISO (SVMETAL_TOOLS · 含图形化安装 App)");
            _ckGuestAgent = MakeCheck("启用统一客体管理代理协同 (GuestHub 127.0.0.1:18095，需开启 NAT 网络)");
            _ckShare = MakeCheck("启用本地沙箱 WebDAV 共享文件夹 (127.0.0.1，按需开启)");
            _tbSharePort = UiHelpers.StyledTextBox("18080");
            _ckDrop = MakeCheck("启用 Windows -> macOS 窗口文件拖拽传输 (SVTransfer)");
            _cbDropTarget = UiHelpers.StyledCombo("desktop", "downloads", "dedicated");
            _tbDropPort = UiHelpers.StyledTextBox("18090");
            _ckDropUi = MakeCheck("拖拽时自动弹出宿主传输进度窗口");

            io.Children.Add(UiHelpers.KeyValueRow("NAT 网络开关", _ckNet));
            io.Children.Add(UiHelpers.KeyValueRow("全局透明代理", _ckGlobalProxy, "需先在宿主机启动 v2rayN 或 Clash；未开启代理客户端时建议保持关闭"));
            io.Children.Add(UiHelpers.KeyValueRow("虚拟网卡模型", _cbNic, "macOS Tahoe 首选 virtio-net-pci (AppleVirtIONet)"));
            io.Children.Add(UiHelpers.KeyValueRow("双向纯文本剪贴板", _ckClip));
            io.Children.Add(UiHelpers.KeyValueRow("只读辅助工具 ISO", _ckIso));
            io.Children.Add(UiHelpers.KeyValueRow("统一客体增强代理", _ckGuestAgent, "详见左侧「✨ 客体增强」页"));
            io.Children.Add(UiHelpers.KeyValueRow("WebDAV 共享文件夹", _ckShare));
            io.Children.Add(UiHelpers.KeyValueRow("WebDAV 本地端口", _tbSharePort));
            io.Children.Add(UiHelpers.KeyValueRow("窗口文件拖拽", _ckDrop, "需同时启用 NAT 网络供客体访问 10.0.2.2"));
            io.Children.Add(UiHelpers.KeyValueRow("拖拽默认保存目录", _cbDropTarget, "desktop=桌面 / downloads=下载 / dedicated=~/SVMetal-Drops"));
            io.Children.Add(UiHelpers.KeyValueRow("SVTransfer 端口", _tbDropPort));
            io.Children.Add(UiHelpers.KeyValueRow("独立进度提示窗", _ckDropUi));
            root.Children.Add(UiHelpers.Card(io));

            // Audio, MIDI, USB
            var aud = new StackPanel();
            aud.Children.Add(UiHelpers.SectionTitle("音频、MIDI 与 USB 透传 [关机修改]"));
            _ckAudio = MakeCheck("启用虚拟音频设备（已继承 hotfix.2 DirectSound 缓冲修复）");
            _cbAudioDev = UiHelpers.StyledCombo("virtio-sound", "usb-audio", "hda", "hybrid");
            _cbAudioBackend = UiHelpers.StyledCombo("dsound", "wav", "none");
            _cbAudioProf = UiHelpers.StyledCombo("studio", "stable", "balanced", "low-latency");
            _cbAudioFmt = UiHelpers.StyledCombo("auto", "f32", "s16");
            _cbAudioRate = UiHelpers.StyledCombo("48000", "44100");
            _ckAudioAutoRate = MakeCheck("自动匹配宿主机默认音频设备采样率（推荐，避免跨 44.1k/48k 重采样）");
            _cbAudioBuf = UiHelpers.StyledCombo("64", "128", "256", "512");
            _cbQemuPrio = UiHelpers.StyledCombo("above_normal", "normal");
            _ckAudioIn = MakeCheck("启用宿主麦克风输入（蓝牙耳机建议关闭，防止切换至 16kHz 单声道 HFP）");
            _ckAudioDiag = MakeCheck("启用轻量级音频诊断追踪（记录缓冲/欠载计数，绝不记录音频正文）");
            _ckMidi = MakeCheck("启用零驱动 Windows <-> CoreMIDI RTP-MIDI 桥接（按需开启）");
            _tbMidiPort = UiHelpers.StyledTextBox("5004");
            _ckUsb = MakeCheck("启用白名单物理 USB 透传（需手动确认 WinUSB/UsbDk，自动拦截宿主关键设备）");
            _tbUsbWhite = UiHelpers.StyledTextBox("");

            aud.Children.Add(UiHelpers.KeyValueRow("音频开关", _ckAudio));
            aud.Children.Add(UiHelpers.KeyValueRow("虚拟音频设备", _cbAudioDev, "首选 virtio-sound；usb-audio 仅输出；hda 仅 OpenCore 启动音"));
            aud.Children.Add(UiHelpers.KeyValueRow("QEMU 宿主后端", _cbAudioBackend, "v0.8.4.1 studio 档位使用 400ms 环 + 120ms 预留 + MMCSS Pro Audio"));
            aud.Children.Add(UiHelpers.KeyValueRow("缓冲档位", _cbAudioProf, "studio=400ms 编曲稳态环（推荐）；stable=240ms；balanced/low-latency=185.76ms"));
            aud.Children.Add(UiHelpers.KeyValueRow("输出采样格式", _cbAudioFmt, "auto=studio 默认 f32（不支持自动回退 s16）；可手动强制 f32 或 s16"));
            aud.Children.Add(UiHelpers.KeyValueRow("自动采样率匹配", _ckAudioAutoRate));
            aud.Children.Add(UiHelpers.KeyValueRow("手动采样率 (Hz)", _cbAudioRate, "仅在关闭「自动采样率匹配」时生效"));
            aud.Children.Add(UiHelpers.KeyValueRow("客体块参考 (samples)", _cbAudioBuf));
            aud.Children.Add(UiHelpers.KeyValueRow("QEMU 进程优先级", _cbQemuPrio, "above_normal 可降低高负载下的音频定时器调度抖动"));
            aud.Children.Add(UiHelpers.KeyValueRow("音频输入（麦克风）", _ckAudioIn, "关闭时 audioin 路由至 none，保持蓝牙 48kHz 立体声"));
            aud.Children.Add(UiHelpers.KeyValueRow("音频诊断追踪", _ckAudioDiag));
            aud.Children.Add(UiHelpers.KeyValueRow("RTP-MIDI 桥接", _ckMidi));
            aud.Children.Add(UiHelpers.KeyValueRow("RTP-MIDI 控制端口", _tbMidiPort));
            aud.Children.Add(UiHelpers.KeyValueRow("USB 透传开关", _ckUsb));
            aud.Children.Add(UiHelpers.KeyValueRow("USB 白名单 (vid:pid)", _tbUsbWhite, "逗号分隔，如 1235:8210；空则自动关闭"));
            root.Children.Add(UiHelpers.Card(aud));

            Content = UiHelpers.ScrollPage(root);
            LoadFromCore();
        }

        private static CheckBox MakeCheck(string text)
        {
            var ck = new CheckBox { Content = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            ck.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");
            return ck;
        }

        public void LoadFromCore()
        {
            var rt = _app.ActiveAdapter.Runtime;
            var caps = rt.Manifest.Capabilities;
            var p = _app.ActiveAdapter.ReadProfile();
            bool canEdit = rt.Manifest.AllowEditConfig && !rt.Manifest.IsReadOnlyBaseline;

            _tbCpu.Text = $"{p.CpuCores} 核 (Skylake-Client-noTSX-IBRS, WHPX)";
            _tbMem.Text = $"{p.MemoryMiB} MiB ({p.MemoryMiB / 1024} GiB)";
            _cbRes.SelectedItem = p.GuestMode; _cbRes.IsEnabled = caps.HighResolution && canEdit;
            _cbRefresh.SelectedIndex = p.RefreshHz == 120 ? 1 : 0; _cbRefresh.IsEnabled = caps.HighRefresh120 && canEdit;
            _cbWindowMode.SelectedIndex = p.WindowMode == "fullscreen" ? 1 : 0; _cbWindowMode.IsEnabled = caps.HighRefresh120 && canEdit;
            _cbScale.SelectedIndex = p.GuestScale == 2 ? 1 : 0; _cbScale.IsEnabled = caps.HighResolution && canEdit;
            _tbDebounce.Text = p.ResizeDebounceMs.ToString(); _tbDebounce.IsEnabled = caps.HighResolution && canEdit;

            _ckNet.IsChecked = p.Network; _ckNet.IsEnabled = caps.Network && canEdit;
            _ckGlobalProxy.IsChecked = caps.GlobalProxy && p.GlobalProxy; _ckGlobalProxy.IsEnabled = caps.GlobalProxy && canEdit;
            _cbNic.SelectedItem = p.NicModel; _cbNic.IsEnabled = caps.Network && canEdit;
            _ckClip.IsChecked = p.Clipboard; _ckClip.IsEnabled = caps.Clipboard && canEdit;
            _ckIso.IsChecked = p.ToolsIso; _ckIso.IsEnabled = caps.ToolsIso && canEdit;
            _ckGuestAgent.IsChecked = p.GuestAgent; _ckGuestAgent.IsEnabled = caps.GuestAgent && canEdit;
            _ckShare.IsChecked = p.FileShare; _ckShare.IsEnabled = caps.FileShare && canEdit;
            _tbSharePort.Text = p.FileSharePort.ToString(); _tbSharePort.IsEnabled = caps.FileShare && canEdit;
            _ckDrop.IsChecked = p.DragDrop; _ckDrop.IsEnabled = caps.DragDrop && canEdit;
            _cbDropTarget.SelectedItem = p.DropTarget; _cbDropTarget.IsEnabled = caps.DragDrop && canEdit;
            _tbDropPort.Text = p.DropPort.ToString(); _tbDropPort.IsEnabled = caps.DragDrop && canEdit;
            _ckDropUi.IsChecked = p.DropUi; _ckDropUi.IsEnabled = caps.DragDrop && canEdit;

            _ckAudio.IsChecked = p.Audio; _ckAudio.IsEnabled = caps.AudioSwitch && canEdit;
            _cbAudioDev.SelectedItem = p.AudioDevice; _cbAudioDev.IsEnabled = caps.AudioSwitch && canEdit;
            _cbAudioBackend.SelectedItem = p.AudioBackend; _cbAudioBackend.IsEnabled = caps.AudioSwitch && canEdit;
            _cbAudioProf.SelectedItem = p.AudioProfile; _cbAudioProf.IsEnabled = caps.AudioSwitch && canEdit;
            _cbAudioFmt.SelectedItem = string.IsNullOrEmpty(p.AudioFormat) ? "auto" : p.AudioFormat; _cbAudioFmt.IsEnabled = caps.AudioSwitch && canEdit;
            _ckAudioAutoRate.IsChecked = p.AudioAutoSampleRate; _ckAudioAutoRate.IsEnabled = caps.AudioSwitch && canEdit;
            _cbAudioRate.SelectedItem = p.AudioSampleRate.ToString(); _cbAudioRate.IsEnabled = caps.AudioSwitch && canEdit;
            _cbAudioBuf.SelectedItem = p.AudioBufferSamples.ToString(); _cbAudioBuf.IsEnabled = caps.AudioSwitch && canEdit;
            _cbQemuPrio.SelectedItem = string.IsNullOrEmpty(p.QemuPriority) ? "above_normal" : p.QemuPriority; _cbQemuPrio.IsEnabled = caps.AudioSwitch && canEdit;
            _ckAudioIn.IsChecked = p.AudioInput; _ckAudioIn.IsEnabled = caps.AudioSwitch && canEdit;
            _ckAudioDiag.IsChecked = p.AudioDiagTrace; _ckAudioDiag.IsEnabled = caps.AudioSwitch && canEdit;
            _ckMidi.IsChecked = p.Midi; _ckMidi.IsEnabled = caps.Midi && canEdit;
            _tbMidiPort.Text = p.MidiPort.ToString(); _tbMidiPort.IsEnabled = caps.Midi && canEdit;
            _ckUsb.IsChecked = p.UsbPassthrough; _ckUsb.IsEnabled = caps.UsbPassthrough && canEdit;
            _tbUsbWhite.Text = string.Join(",", p.UsbWhitelist ?? new List<string>()); _tbUsbWhite.IsEnabled = caps.UsbPassthrough && canEdit;

            _lblCapabilityNote.Text = rt.Manifest.IsReadOnlyBaseline
                ? $"当前为冻结基线 {rt.Manifest.Id}（全部只读保护，禁止修改）。"
                : $"当前适配器：{rt.Manifest.Id} | 120Hz 支持={caps.HighRefresh120} | 统一磁盘解耦={caps.DecoupledDisk} | 客体代理={caps.GuestAgent}";

            _lblRunningHint.Text = DiskManagerService.IsAnyQemuRunning()
                ? "提示：当前检测到 QEMU 正在运行。修改分辨率、刷新率与设备配置需在虚拟机正常关机后保存，管理器不会擅自重启虚拟机。"
                : "当前虚拟机未运行，可安全修改并保存配置。";
            _lblRunningHint.SetResourceReference(TextBlock.ForegroundProperty, DiskManagerService.IsAnyQemuRunning() ? "Warn" : "TextSecondary");
        }

        private void ApplyDisplayPreset(string preset)
        {
            var caps = _app.ActiveAdapter.Runtime.Manifest.Capabilities;
            bool enableEveryday = preset != "safe-720p60";
            switch (preset)
            {
                case "safe-720p60":
                    _cbRes.SelectedItem = "1280x720"; _cbScale.SelectedIndex = 0; _cbRefresh.SelectedIndex = 0; _cbWindowMode.SelectedIndex = 0;
                    _ckNet.IsChecked = false; _ckClip.IsChecked = false; _ckIso.IsChecked = false;
                    _ckGuestAgent.IsChecked = false; _ckAudio.IsChecked = false; _ckAudioIn.IsChecked = false;
                    _ckMidi.IsChecked = false; _ckShare.IsChecked = false; _ckDrop.IsChecked = false; _ckUsb.IsChecked = false;
                    break;
                case "std-1080p60":
                    _cbRes.SelectedItem = "1920x1080"; _cbScale.SelectedIndex = 0; _cbRefresh.SelectedIndex = 0; _cbWindowMode.SelectedIndex = 0;
                    break;
                case "hd-1440p60":
                    _cbRes.SelectedItem = "2560x1440"; _cbScale.SelectedIndex = 0; _cbRefresh.SelectedIndex = 0; _cbWindowMode.SelectedIndex = 0;
                    break;
                case "hr-1440p120":
                    _cbRes.SelectedItem = "2560x1440"; _cbScale.SelectedIndex = 0; _cbRefresh.SelectedIndex = caps.HighRefresh120 ? 1 : 0; _cbWindowMode.SelectedIndex = 0;
                    break;
                case "native-1600p60":
                    _cbRes.SelectedItem = "2560x1600"; _cbScale.SelectedIndex = 1; _cbRefresh.SelectedIndex = 0; _cbWindowMode.SelectedIndex = 0;
                    break;
                case "native-1600p120":
                    _cbRes.SelectedItem = "2560x1600"; _cbScale.SelectedIndex = 1; _cbRefresh.SelectedIndex = caps.HighRefresh120 ? 1 : 0; _cbWindowMode.SelectedIndex = 0;
                    break;
            }
            if (enableEveryday)
            {
                _ckNet.IsChecked = caps.Network;
                _ckAudio.IsChecked = caps.AudioSwitch;
                _ckAudioIn.IsChecked = false;
                _ckAudioDiag.IsChecked = true;
                _ckClip.IsChecked = caps.Clipboard;
                _ckDrop.IsChecked = caps.DragDrop;
                _ckIso.IsChecked = caps.ToolsIso;
                _ckGuestAgent.IsChecked = caps.GuestAgent;
            }
            _app.Config.LastPreset = preset;
            _showBanner($"已填充预设「{preset}」（默认已开启音频/网络/剪贴板/拖拽/工具ISO/客体代理），请点击「保存至 Core profile.json」生效。");
        }

        private void ApplyRolePreset(string name)
        {
            var caps = _app.ActiveAdapter.Runtime.Manifest.Capabilities;
            if (name == "DailyDesktop")
            {
                _cbRes.SelectedItem = "1920x1080"; _cbScale.SelectedIndex = 0; _cbRefresh.SelectedIndex = 0; _cbWindowMode.SelectedIndex = 0;
                _ckNet.IsChecked = caps.Network; _ckClip.IsChecked = caps.Clipboard; _ckIso.IsChecked = caps.ToolsIso;
                _ckGuestAgent.IsChecked = caps.GuestAgent;
                _ckAudio.IsChecked = caps.AudioSwitch; _cbAudioProf.SelectedItem = "balanced"; _cbAudioBuf.SelectedItem = "256";
                _ckAudioIn.IsChecked = false; _ckAudioDiag.IsChecked = true;
                _ckMidi.IsChecked = false; _ckShare.IsChecked = false; _ckDrop.IsChecked = caps.DragDrop;
            }
            else if (name == "MusicStudio")
            {
                _cbRes.SelectedItem = "1920x1080"; _cbScale.SelectedIndex = 0; _cbRefresh.SelectedIndex = 0; _cbWindowMode.SelectedIndex = 0;
                _ckNet.IsChecked = caps.Network; _ckClip.IsChecked = caps.Clipboard; _ckIso.IsChecked = caps.ToolsIso;
                _ckGuestAgent.IsChecked = caps.GuestAgent;
                _ckAudio.IsChecked = caps.AudioSwitch; _cbAudioDev.SelectedItem = "virtio-sound";
                _cbAudioBackend.SelectedItem = "dsound"; _cbAudioProf.SelectedItem = "studio"; _cbAudioFmt.SelectedItem = "auto";
                _ckAudioAutoRate.IsChecked = true; _cbAudioRate.SelectedItem = "48000"; _cbAudioBuf.SelectedItem = "512"; _cbQemuPrio.SelectedItem = "above_normal";
                _ckAudioIn.IsChecked = false; _ckAudioDiag.IsChecked = true;
                _ckMidi.IsChecked = caps.Midi; _ckShare.IsChecked = caps.FileShare; _ckDrop.IsChecked = caps.DragDrop;
            }
            _app.Config.LastPreset = name;
            _showBanner($"已填充场景预设「{name}」，请点击「保存至 Core profile.json」生效。");
        }

        private void OnSave()
        {
            if (DiskManagerService.IsAnyQemuRunning())
            {
                _showBanner("虚拟机正在运行中！分辨率、刷新率与设备变更需先正常关机后再保存，管理器不会擅自重启虚拟机。");
                return;
            }
            try
            {
                var p = _app.ActiveAdapter.ReadProfile();
                p.GuestMode = _cbRes.SelectedItem as string ?? "1280x720";
                p.GuestScale = _cbScale.SelectedIndex == 1 ? 2 : 1;
                p.RefreshHz = _cbRefresh.SelectedIndex == 1 ? 120 : 60;
                p.WindowMode = _cbWindowMode.SelectedIndex == 1 ? "fullscreen" : "windowed";
                int.TryParse(_tbDebounce.Text, out int deb); p.ResizeDebounceMs = deb;
                p.Network = _ckNet.IsChecked == true;
                p.GlobalProxy = _ckGlobalProxy.IsChecked == true;
                p.NicModel = _cbNic.SelectedItem as string ?? "virtio-net-pci";
                p.Clipboard = _ckClip.IsChecked == true;
                p.ToolsIso = _ckIso.IsChecked == true;
                p.GuestAgent = _ckGuestAgent.IsChecked == true;
                p.GuestHubPort = _app.Config.GuestHubPort;
                p.FileShare = _ckShare.IsChecked == true;
                if (int.TryParse(_tbSharePort.Text, out int sp)) p.FileSharePort = sp;
                p.DragDrop = _ckDrop.IsChecked == true;
                p.DropTarget = _cbDropTarget.SelectedItem as string ?? "desktop";
                if (int.TryParse(_tbDropPort.Text, out int dp)) p.DropPort = dp;
                p.DropUi = _ckDropUi.IsChecked == true;
                p.Audio = _ckAudio.IsChecked == true;
                p.AudioDevice = _cbAudioDev.SelectedItem as string ?? "virtio-sound";
                p.AudioBackend = _cbAudioBackend.SelectedItem as string ?? "dsound";
                p.AudioProfile = _cbAudioProf.SelectedItem as string ?? "studio";
                p.AudioFormat = _cbAudioFmt.SelectedItem as string ?? "auto";
                p.AudioAutoSampleRate = _ckAudioAutoRate.IsChecked == true;
                if (int.TryParse(_cbAudioRate.SelectedItem as string, out int ar)) p.AudioSampleRate = ar;
                if (int.TryParse(_cbAudioBuf.SelectedItem as string, out int ab)) p.AudioBufferSamples = ab;
                p.QemuPriority = _cbQemuPrio.SelectedItem as string ?? "above_normal";
                p.AudioInput = _ckAudioIn.IsChecked == true;
                p.AudioDiagTrace = _ckAudioDiag.IsChecked == true;
                p.Midi = _ckMidi.IsChecked == true;
                if (int.TryParse(_tbMidiPort.Text, out int mp)) p.MidiPort = mp;
                p.UsbPassthrough = _ckUsb.IsChecked == true;
                p.UsbWhitelist = (_tbUsbWhite.Text ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();

                _app.ActiveAdapter.SaveProfile(p);
                _app.SaveConfig();
                LoadFromCore();
                _showBanner($"配置已保存：{p.GuestMode} @{p.RefreshHz}Hz ({p.WindowMode}, Scale={p.GuestScale})。");
            }
            catch (Exception ex)
            {
                _showBanner($"保存失败：{ex.Message}");
            }
        }

        private void OnReset720p()
        {
            if (DiskManagerService.IsAnyQemuRunning())
            {
                _showBanner("请先关闭虚拟机再重置配置。");
                return;
            }
            try
            {
                _app.ActiveAdapter.ResetToSafe720p();
                LoadFromCore();
                _showBanner("已恢复最小安全 720p 60Hz 回退配置（所有实验性功能已关闭，已保留日用磁盘关联）。");
            }
            catch (Exception ex) { _showBanner($"重置失败：{ex.Message}"); }
        }
    }
}
