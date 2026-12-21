using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using SVMetalManager.Models;

namespace SVMetalManager.UI.Pages
{
    public class MonitorPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly SparklineChart _chCpu, _chMem, _chGpu, _chTemp, _chFps, _chFrameMs, _chNet;
        private readonly TextBlock _txtGuestDetails;
        private readonly TextBlock _txtDetails;
        private readonly ComboBox _cbInterval;

        public MonitorPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("实时监控（宿主 / QEMU 进程 / macOS 客体三层严格区分）",
                "真实宿主硬件、QEMU 进程、目标 NVIDIA GPU 与统一客体代理遥测（无法获取的指标严格显示 N/A，绝不模拟或伪造数据）"));

            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            var lblInt = new TextBlock { Text = "采样间隔：", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) };
            lblInt.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            bar.Children.Add(lblInt);
            _cbInterval = UiHelpers.StyledCombo("500 ms", "1000 ms", "2000 ms", "5000 ms");
            _cbInterval.MinWidth = 110;
            _cbInterval.Margin = new Thickness(0, 0, 12, 6);
            _cbInterval.SelectedIndex = _app.Config.TelemetryIntervalMs <= 500 ? 0 : _app.Config.TelemetryIntervalMs <= 1000 ? 1 : _app.Config.TelemetryIntervalMs <= 2000 ? 2 : 3;
            _cbInterval.SelectionChanged += (_, __) =>
            {
                int[] vals = { 500, 1000, 2000, 5000 };
                if (_cbInterval.SelectedIndex >= 0)
                {
                    _app.Telemetry.SetInterval(vals[_cbInterval.SelectedIndex]);
                    _app.SaveConfig();
                }
            };
            bar.Children.Add(_cbInterval);
            bar.Children.Add(UiHelpers.ActionButton("📊 导出历史遥测 CSV", OnExportCsv, primary: true));
            root.Children.Add(bar);

            var chartsGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -10, 0) };
            _chCpu     = new SparklineChart("Windows 宿主 CPU 占用率", "%", "#38BDF8", 100) { Margin = new Thickness(0, 0, 10, 10) };
            _chMem     = new SparklineChart("Windows 宿主物理内存已用", " GiB", "#818CF8", 128) { Margin = new Thickness(0, 0, 10, 10) };
            _chGpu     = new SparklineChart("目标 GPU 占用率", "%", "#34D399", 100) { Margin = new Thickness(0, 0, 10, 10) };
            _chTemp    = new SparklineChart("目标 GPU 温度", "°C", "#FBBF24", 90) { Margin = new Thickness(0, 0, 10, 10) };
            _chFps     = new SparklineChart("图形去重真实新帧率 (Host Unique FPS)", " FPS", "#2DD4BF", 125) { Margin = new Thickness(0, 0, 10, 10) };
            _chFrameMs = new SparklineChart("图形 P95 帧时间 (ms)", " ms", "#FB923C", 35) { Margin = new Thickness(0, 0, 10, 10) };
            chartsGrid.Children.Add(_chCpu);
            chartsGrid.Children.Add(_chMem);
            chartsGrid.Children.Add(_chGpu);
            chartsGrid.Children.Add(_chTemp);
            chartsGrid.Children.Add(_chFps);
            chartsGrid.Children.Add(_chFrameMs);
            root.Children.Add(chartsGrid);

            _chNet = new SparklineChart("Windows 宿主网卡实时吞吐 (RX+TX，与 macOS 客体网络分开统计)", " KB/s", "#F472B6", 0) { Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(_chNet);

            // Dedicated macOS Guest Real-Time Telemetry Card
            var guestPanel = new StackPanel();
            guestPanel.Children.Add(UiHelpers.SectionTitle("macOS 客体实时监控（由内置统一客体代理轻量采集，未连接时全部显示 N/A）"));
            _txtGuestDetails = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            _txtGuestDetails.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            guestPanel.Children.Add(_txtGuestDetails);
            root.Children.Add(UiHelpers.Card(guestPanel));

            // Host & QEMU Detailed Card
            var detPanel = new StackPanel();
            detPanel.Children.Add(UiHelpers.SectionTitle("Windows 宿主、QEMU 进程与目标 NVIDIA GPU 完整明细"));
            _txtDetails = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap
            };
            _txtDetails.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            detPanel.Children.Add(_txtDetails);
            root.Children.Add(UiHelpers.Card(detPanel));

            Content = UiHelpers.ScrollPage(root);
        }

        private void OnExportCsv()
        {
            var dlg = new SaveFileDialog
            {
                FileName = $"svmetal-telemetry-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
                Filter = "CSV 文件 (*.csv)|*.csv"
            };
            if (dlg.ShowDialog() == true)
            {
                _app.Telemetry.ExportHistoryCsv(dlg.FileName);
                _showBanner($"已导出遥测历史至：{dlg.FileName}");
            }
        }

        private static string FormatUptime(long? sec)
        {
            if (!sec.HasValue) return "N/A";
            var ts = TimeSpan.FromSeconds(sec.Value);
            return $"{(int)ts.TotalHours}h {ts.Minutes}m {ts.Seconds}s";
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            var hist = _app.Telemetry.GetHistory();
            _chCpu.SetData(hist.Select(x => x.HostCpuPercent).ToList());
            _chMem.SetData(hist.Select(x => x.HostUsedPhysGiB).ToList());
            _chGpu.SetData(hist.Select(x => x.GpuUtilPercent).ToList());
            _chTemp.SetData(hist.Select(x => x.GpuTempC).ToList());
            _chFps.SetData(hist.Select(x => x.HostUniqueFps ?? x.HostPresentHz ?? 0.0).ToList());
            _chFrameMs.SetData(hist.Select(x => x.FrameTimeP95Ms ?? x.HostFrameTimeMs ?? 0.0).ToList());
            _chNet.SetData(hist.Select(x => x.HostNetRxKBps + x.HostNetTxKBps).ToList());

            var g = s.Guest;
            if (g != null && g.Connected)
            {
                string compSummary = string.Join(" | ", g.Components.Values.Select(c => $"{c.Id}:{(c.Running ? "运行" : "停止")}"));
                _txtGuestDetails.Text =
                    $"连接状态   : 已连接 (SVGuestAgent v{g.AgentVersion} · 最近心跳 {g.LastHeartbeat:HH:mm:ss})\n" +
                    $"macOS 版本 : {g.MacosVersion}  |  系统运行时间: {FormatUptime(g.UptimeSeconds)}\n" +
                    $"客体 CPU   : {(g.CpuPercent.HasValue ? $"{g.CpuPercent:F1}%" : "N/A")}  |  客体内存: {(g.MemUsedGiB.HasValue ? $"{g.MemUsedGiB:F2} / {g.MemTotalGiB:F2} GiB" : "N/A")}\n" +
                    $"客体磁盘   : {(g.DiskUsedGiB.HasValue ? $"{g.DiskUsedGiB:F1} / {g.DiskTotalGiB:F1} GiB" : "N/A")}  |  客体网络 RX/TX: {(g.NetRxKBps.HasValue ? $"{g.NetRxKBps:F1} / {g.NetTxKBps:F1} KB/s" : "N/A")}\n" +
                    $"客体显示   : {g.DisplayRes} @ {g.DisplayHz}  |  客体音频: {g.AudioDevice} ({g.AudioSampleRate})\n" +
                    $"增强组件   : {compSummary}";
            }
            else
            {
                _txtGuestDetails.Text =
                    "连接状态   : 未连接（GuestHub 环回监听=" + (s.GuestHubAlive ? "在线" : "离线") + "；需在 macOS 中安装统一客体代理后方可获取真实客体数据）\n" +
                    "macOS 版本 : N/A  |  系统运行时间: N/A\n" +
                    "客体 CPU   : N/A  |  客体内存: N/A\n" +
                    "客体磁盘   : N/A  |  客体网络 RX/TX: N/A\n" +
                    "客体显示   : N/A  |  客体音频: N/A\n" +
                    "增强组件   : N/A（请前往左侧「✨ 客体增强」页查看图形化安装引导）";
            }

            _txtDetails.Text =
                $"[Windows 宿主 CPU / 内存]\n" +
                $"  宿主 CPU: {s.HostCpuPercent:F1}% | 已用内存: {s.HostUsedPhysGiB:F2}/{s.HostTotalPhysGiB:F1} GiB | 可用内存: {s.HostAvailPhysGiB:F2} GiB | 可用提交: {s.HostAvailCommitGiB:F2} GiB\n" +
                $"[QEMU 进程]\n" +
                $"  状态: {(s.QemuRunning ? $"运行中 (PID {s.QemuPid})" : "未运行")} | CPU: {(s.QemuRunning ? $"{s.QemuCpuPercent:F1}%" : "N/A")} | 内存: {(s.QemuRunning ? $"{s.QemuMemoryMiB:F0} MiB" : "N/A")} | 磁盘 R/W: {(s.QemuRunning ? $"{s.QemuDiskReadMBs:F2} / {s.QemuDiskWriteMBs:F2} MB/s" : "N/A")}\n" +
                $"[目标 NVIDIA GPU 硬件 (UUID 锁定)]\n" +
                $"  型号: {s.GpuName} | UUID: {s.GpuUuid} (匹配={s.GpuUuidMatches})\n" +
                $"  占用: {s.GpuUtilPercent:F0}% | 显存: {s.GpuVramUsedMiB:F0}/{s.GpuVramTotalMiB:F0} MiB | 温度: {s.GpuTempC:F1}°C | 功耗: {s.GpuPowerW:F2} W\n" +
                $"  频率: 核心 {s.GpuCoreClockMHz:F0} MHz / 显存 {s.GpuMemClockMHz:F0} MHz | PCIe: {s.GpuPcieLink} | Replay: {s.PcieReplayCount?.ToString() ?? "无新采样"} (Rollover={s.PcieReplayRollover?.ToString() ?? "-"})\n" +
                $"  QEMU GPU Engine: {s.QemuGpuEngineActivity}\n" +
                $"[图形与音频 (真实可获取 vs N/A 明确区分)]\n" +
                $"  RGFX 模式: {s.GuestResolution} @{s.DeclaredRefreshHz?.ToString() ?? "N/A"}Hz | Host Swapchain: {s.HostSwapchainResolution} (重建={s.SwapchainRebuildCount}, PresentMode={s.VulkanPresentMode})\n" +
                $"  客体新帧: {(s.GuestNewFps.HasValue ? $"{s.GuestNewFps:F1} FPS" : "N/A")} | 宿主呈现: {(s.HostPresentHz.HasValue ? $"{s.HostPresentHz:F1} FPS" : "N/A")} | 真实去重新帧: {(s.HostUniqueFps.HasValue ? $"{s.HostUniqueFps:F1} FPS" : "N/A")} | 重复率: {(s.DuplicateFramePct.HasValue ? $"{s.DuplicateFramePct:F1}%" : "N/A")}\n" +
                $"  帧时间 P95/P99: {(s.FrameTimeP95Ms.HasValue ? $"{s.FrameTimeP95Ms:F2}/{s.FrameTimeP99Ms:F2} ms" : "N/A")} | 掉帧={s.DroppedFrames?.ToString() ?? "N/A"} | Vulkan 错误={s.VulkanErrorCount} | Device Lost={s.DeviceLostCount}\n" +
                $"  音频配置: {(s.AudioEnabled ? $"{s.AudioDevice}/{s.AudioBackend} {s.AudioSampleRate}Hz/{s.AudioBufferSamples}smp" : "已关闭")} | 欠载统计: {s.AudioUnderrunStatus}\n" +
                $"[磁盘、网络与辅助服务]\n" +
                $"  虚拟磁盘实际大小: {(s.DiskExists ? $"{s.DiskActualGiB:F2} GiB" : "尚未就绪")} | 宿主网卡 RX/TX: {s.HostNetRxKBps:F1} / {s.HostNetTxKBps:F1} KB/s\n" +
                $"  辅助服务: 安全监控={s.MonitorAlive} | GuestHub={s.GuestHubAlive} | WebDAV={s.WebDavAlive} | SVTransfer={s.TransferAlive} | RTP-MIDI={s.MidiAlive} | 剪贴板={s.ClipboardAlive}";
        }
    }
}
