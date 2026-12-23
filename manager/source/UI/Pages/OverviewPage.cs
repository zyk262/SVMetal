using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SVMetalManager.Models;

namespace SVMetalManager.UI.Pages
{
    public class OverviewPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBlock _lblCore;
        private readonly TextBlock _lblState;
        private readonly TextBlock _lblStateDetail;
        private readonly TextBlock _kpiGpuVal, _kpiGpuSub;
        private readonly TextBlock _kpiMemVal, _kpiMemSub;
        private readonly TextBlock _kpiMonVal, _kpiMonSub;
        private readonly TextBlock _kpiDiskVal, _kpiDiskSub;
        private readonly TextBlock _txtHardware;
        private readonly ListBox _listRuns;

        public OverviewPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("概览", "SVMetal 虚拟机核心运行状态、硬件环境与一键安全生命周期控制"));

            // Status & Quick Actions Card
            var topGrid = new DockPanel();
            var leftInfo = new StackPanel();
            _lblCore = UiHelpers.PrimaryText("", 15, FontWeights.Bold);
            var stRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
            _lblState = UiHelpers.PrimaryText("状态：-", 13.5, FontWeights.SemiBold);
            _lblState.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            stRow.Children.Add(_lblState);
            _lblStateDetail = UiHelpers.MutedText("", 12);
            leftInfo.Children.Add(_lblCore);
            leftInfo.Children.Add(stRow);
            leftInfo.Children.Add(_lblStateDetail);
            DockPanel.SetDock(leftInfo, Dock.Top);
            topGrid.Children.Add(leftInfo);

            var btnWrap = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            btnWrap.Children.Add(UiHelpers.ActionButton("▶ 正常启动 (真实 macOS)", () => TriggerLaunch("Guest", false), primary: true));
            btnWrap.Children.Add(UiHelpers.ActionButton("⚡ 上次配置快速启动", () => TriggerLaunch("Guest", false)));
            btnWrap.Children.Add(UiHelpers.ActionButton("🛡 安全模式启动 (720p)", () => TriggerLaunch("Guest", true)));
            btnWrap.Children.Add(UiHelpers.ActionButton("🧪 无盘 Firmware 自检", () => TriggerLaunch("Firmware", false)));
            btnWrap.Children.Add(UiHelpers.ActionButton("🔒 启动独立管理员监控 (UAC)", OnStartMonitor));
            btnWrap.Children.Add(UiHelpers.ActionButton("⏻ 正常关机 (ACPI/QMP)", OnGracefulShutdown, danger: true));
            topGrid.Children.Add(btnWrap);
            root.Children.Add(UiHelpers.Card(topGrid));

            // 4 KPI Cards
            var kpiGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -10, 2) };
            var g1 = UiHelpers.KpiCard("目标 NVIDIA GPU", "-", "UUID 检测中");
            _kpiGpuVal = g1.valBlock; _kpiGpuSub = g1.subBlock;
            var g2 = UiHelpers.KpiCard("宿主可用内存 / 提交", "-", "门槛 42 / 44 GiB");
            _kpiMemVal = g2.valBlock; _kpiMemSub = g2.subBlock;
            var g3 = UiHelpers.KpiCard("独立管理员安全监控", "-", "Watch-NVIDIA.ps1");
            _kpiMonVal = g3.valBlock; _kpiMonSub = g3.subBlock;
            var g4 = UiHelpers.KpiCard("独立虚拟磁盘状态", "-", "macOS-Daily.qcow2");
            _kpiDiskVal = g4.valBlock; _kpiDiskSub = g4.subBlock;
            kpiGrid.Children.Add(g1.card);
            kpiGrid.Children.Add(g2.card);
            kpiGrid.Children.Add(g3.card);
            kpiGrid.Children.Add(g4.card);
            root.Children.Add(kpiGrid);

            // Hardware & Recent Runs side-by-side
            var bottomGrid = new Grid();
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            bottomGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

            var hwPanel = new StackPanel();
            hwPanel.Children.Add(UiHelpers.SectionTitle("硬件与环境概览"));
            _txtHardware = UiHelpers.MutedText("", 12.2);
            hwPanel.Children.Add(_txtHardware);
            var hwCard = UiHelpers.Card(hwPanel, new Thickness(0));
            Grid.SetColumn(hwCard, 0);
            bottomGrid.Children.Add(hwCard);

            var runPanel = new StackPanel();
            runPanel.Children.Add(UiHelpers.SectionTitle("最近运行记录 (runs\\*)"));
            _listRuns = new ListBox
            {
                Height = 165,
                BorderThickness = new Thickness(1),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11.5
            };
            _listRuns.SetResourceReference(ListBox.BackgroundProperty, "BgInput");
            _listRuns.SetResourceReference(ListBox.ForegroundProperty, "TextPrimary");
            _listRuns.SetResourceReference(ListBox.BorderBrushProperty, "BorderSubtle");
            runPanel.Children.Add(_listRuns);
            var openRunsBtn = UiHelpers.ActionButton("打开原始运行目录", () =>
            {
                string d = Path.Combine(_app.ActiveAdapter.Runtime.TiWorkPath, "runs");
                if (Directory.Exists(d)) Process.Start("explorer.exe", d);
            });
            openRunsBtn.Margin = new Thickness(0, 8, 0, 0);
            runPanel.Children.Add(openRunsBtn);
            var runCard = UiHelpers.Card(runPanel, new Thickness(0));
            Grid.SetColumn(runCard, 2);
            bottomGrid.Children.Add(runCard);

            root.Children.Add(bottomGrid);
            Content = UiHelpers.ScrollPage(root);
            RefreshStatic();
        }

        private async void TriggerLaunch(string mode, bool safeMode)
        {
            if (mode == "Guest")
            {
                var ans = MessageBox.Show(
                    "即将执行全部安全预检并在适用软件许可范围内手动启动真实 macOS 客体。\n\n确认继续启动？",
                    "SVMetal 启动确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ans != MessageBoxResult.Yes) return;
            }
            _showBanner($"正在执行 {mode} 启动流程...");
            var res = await _app.Lifecycle.LaunchAsync(_app.ActiveAdapter, mode, safeMode);
            _showBanner(res.message);
            if (!res.ok)
            {
                MessageBox.Show(res.message, $"SVMetal {mode} 启动未通过", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            RefreshStatic();
        }

        private async void OnStartMonitor()
        {
            _showBanner("正在请求 UAC 启动独立管理员安全监控 (Watch-NVIDIA.ps1)...");
            bool ok = await System.Threading.Tasks.Task.Run(() => _app.Lifecycle.LaunchIndependentAdminMonitor(_app.ActiveAdapter));
            _showBanner(ok ? "独立管理员安全监控已就绪（guard.alive 心跳正常）。" : "未启动独立管理员安全监控（可能已取消 UAC）。");
            RefreshStatic();
        }

        private async void OnGracefulShutdown()
        {
            var res = await _app.Lifecycle.RequestGracefulShutdownAsync(_app.ActiveAdapter);
            _showBanner(res.message);
        }

        public void RefreshStatic()
        {
            var rt = _app.ActiveAdapter.Runtime;
            var prof = _app.ActiveAdapter.ReadProfile();
            _lblCore.Text = $"{rt.Manifest.DisplayName}  |  {rt.Manifest.MacosVersion}";
            _lblState.Text = $"当前状态：{_app.Lifecycle.State.ToDisplayName()}";
            _lblStateDetail.Text = $"{_app.Lifecycle.StatusDetail}  ·  验收状态：{rt.Manifest.AcceptanceStatus}";

            _txtHardware.Text =
                $"宿主 CPU：AMD Ryzen AI Max+ 395 | 虚拟 CPU：{prof.CpuCores} 核（只读）\n" +
                $"虚拟内存：{prof.MemoryMiB / 1024} GiB（只读） | 目标显示：{prof.GuestMode} @{prof.RefreshHz}Hz ({prof.WindowMode}, Scale={prof.GuestScale})\n" +
                $"渲染显卡：{_app.Config.AllowedGpuName} ({_app.Config.AllowedGpuPciId})\n" +
                $"锁定 UUID：{_app.Config.AllowedGpuUuid}\n" +
                $"网络：{(prof.Network ? (prof.GlobalProxy && rt.Manifest.Capabilities.GlobalProxy ? $"全局透明代理 ({prof.NicModel})" : $"NAT ({prof.NicModel})") : "关闭")} | 音频：{(prof.Audio ? $"{prof.AudioDevice}/{prof.AudioBackend} {prof.AudioProfile}/{prof.AudioFormat}" : "关闭")} | 统一客体代理：{(_app.GuestHub.IsGuestConnected ? $"已连接 (v{_app.GuestHub.LatestTelemetry.AgentVersion})" : "未连接")}\n" +
                $"剪贴板：{(prof.Clipboard ? "开启" : "关闭")} | 拖拽传输：{(prof.DragDrop ? $"开启 ({prof.DropTarget})" : "关闭")} | WebDAV：{(prof.FileShare ? "开启" : "关闭")} | MIDI：{(prof.Midi ? "开启" : "关闭")}\n" +
                $"磁盘关联：{rt.DiskSourceLabel} ({rt.DiskPath})\n" +
                $"Core 目录：{rt.RootPath}";

            _kpiDiskVal.Text = rt.DiskReady ? (rt.IsDecoupledDisk ? "统一日用盘" : "独立磁盘就绪") : "未就绪";
            _kpiDiskSub.Text = rt.DiskReady
                ? $"{(File.Exists(rt.DiskPath) ? new FileInfo(rt.DiskPath).Length / 1073741824.0 : 0):F1} GiB ({rt.DiskSourceLabel})"
                : "可离线零复制迁移现有日用盘，免重复复制 57 GiB";

            _listRuns.Items.Clear();
            foreach (string dir in _app.ActiveAdapter.ListRunDirs().Take(12))
            {
                string name = Path.GetFileName(dir);
                string ex = File.Exists(Path.Combine(dir, "exit.txt")) ? File.ReadAllText(Path.Combine(dir, "exit.txt")).Trim() : "未记录";
                _listRuns.Items.Add($"{name}   |   exit={ex}");
            }
            if (_listRuns.Items.Count == 0) _listRuns.Items.Add("（当前版本暂无运行记录）");
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            _lblState.Text = $"当前状态：{_app.Lifecycle.State.ToDisplayName()}";
            _lblStateDetail.Text = _app.Lifecycle.StatusDetail;

            _kpiGpuVal.Text = s.GpuAvailable ? $"{s.GpuTempC:F0}°C · {s.GpuPowerW:F1}W" : "不可用";
            _kpiGpuSub.Text = s.GpuAvailable
                ? $"占用 {s.GpuUtilPercent:F0}% | 显存 {s.GpuVramUsedMiB:F0}/{s.GpuVramTotalMiB:F0} MiB | Replay={s.PcieReplayCount?.ToString() ?? "-"}"
                : "未检测到目标 NVIDIA GPU";

            _kpiMemVal.Text = $"{s.HostAvailPhysGiB:F1} / {s.HostAvailCommitGiB:F1} GiB";
            _kpiMemSub.Text = $"宿主总计 {s.HostTotalPhysGiB:F0} GiB | CPU {s.HostCpuPercent:F1}%";

            _kpiMonVal.Text = s.MonitorAlive ? "监控在线" : "未运行";
            _kpiMonVal.SetResourceReference(TextBlock.ForegroundProperty, s.MonitorAlive ? "Success" : "Warn");
            _kpiMonSub.Text = s.MonitorAlive ? "独立管理员进程心跳正常" : "启动前需先开启独立管理员监控";
        }
    }
}
