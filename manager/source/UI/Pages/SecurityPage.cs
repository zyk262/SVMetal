using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SVMetalManager.UI.Pages
{
    public class SecurityPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly StackPanel _checksPanel;
        private readonly TextBox _tbExtra;

        public SecurityPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("安全中心",
                "GPU UUID、安全阈值、独立管理员监控、STOP 锁与 WATCHDOG 转储审计（绝不自动清锁、绝不降阈值、绝不绕过 UAC）"));

            var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            btns.Children.Add(UiHelpers.ActionButton("🛡 立即执行全面安全检查", RefreshAudit, primary: true));
            btns.Children.Add(UiHelpers.ActionButton("🔒 启动独立管理员监控 (UAC)", async () =>
            {
                bool ok = await System.Threading.Tasks.Task.Run(() => _app.Lifecycle.LaunchIndependentAdminMonitor(_app.ActiveAdapter));
                _showBanner(ok ? "独立管理员安全监控已启动。" : "未能启动管理员监控。");
                RefreshAudit();
            }));
            root.Children.Add(btns);

            _checksPanel = new StackPanel();
            root.Children.Add(UiHelpers.Card(_checksPanel));

            var exPanel = new StackPanel();
            exPanel.Children.Add(UiHelpers.SectionTitle("STOP 保护锁、WATCHDOG 转储与异常退出历史（只读）"));
            _tbExtra = UiHelpers.StyledTextBox("", readOnly: true);
            _tbExtra.AcceptsReturn = true;
            _tbExtra.Height = 220;
            _tbExtra.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _tbExtra.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            exPanel.Children.Add(_tbExtra);
            root.Children.Add(UiHelpers.Card(exPanel));

            Content = UiHelpers.ScrollPage(root);
            RefreshAudit();
        }

        public void RefreshAudit()
        {
            var rep = _app.Security.RunFullAudit(_app.ActiveAdapter, _app.Telemetry.Latest, requireDiskAndMonitor: true);
            _checksPanel.Children.Clear();
            _checksPanel.Children.Add(UiHelpers.SectionTitle(
                $"安全检查清单 ({rep.CheckedAt:HH:mm:ss}) — {(rep.AllBlockingPassed ? "全部阻断项通过" : "存在阻断项，已禁止启动")}"));

            foreach (var it in rep.Items)
            {
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                string mark = it.Passed ? "✅" : (it.Blocking ? "⛔" : "⚠");
                head.Children.Add(UiHelpers.PrimaryText($"{mark} {it.Name}", 13, FontWeights.SemiBold));
                head.Children.Add(UiHelpers.Badge(it.Passed ? "通过" : (it.Blocking ? "阻断启动" : "提示"), it.Passed ? "Success" : (it.Blocking ? "Danger" : "Warn")));
                row.Children.Add(head);
                row.Children.Add(UiHelpers.MutedText("  " + it.Detail, 11.8));
                if (!string.IsNullOrEmpty(it.Advice))
                    row.Children.Add(UiHelpers.MutedText("  建议：" + it.Advice, 11.5));
                _checksPanel.Children.Add(row);
            }

            var sb = new StringBuilder();
            sb.AppendLine("=== STOP.txt 保护锁记录（管理器严禁自动删除） ===");
            if (rep.StopLocks.Count == 0) sb.AppendLine("  （当前版本无 STOP 锁）");
            else foreach (var l in rep.StopLocks) sb.AppendLine("  " + l);

            sb.AppendLine("\n=== Windows LiveKernelReports WATCHDOG 转储（最近 10 条） ===");
            if (rep.WatchdogDumps.Count == 0) sb.AppendLine("  （无转储记录）");
            else foreach (var d in rep.WatchdogDumps) sb.AppendLine("  " + d);

            sb.AppendLine("\n=== 异常退出历史 (runs\\*) ===");
            if (rep.AbnormalExitHistory.Count == 0) sb.AppendLine("  （当前版本未发现异常退出记录）");
            else foreach (var a in rep.AbnormalExitHistory) sb.AppendLine("  " + a);

            _tbExtra.Text = sb.ToString();
        }
    }
}
