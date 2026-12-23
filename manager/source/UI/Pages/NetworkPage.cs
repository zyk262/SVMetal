using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.UI.Pages
{
    public class NetworkPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly CheckBox _ckGlobalProxy;
        private readonly TextBlock _lblProxyStatus;
        private readonly TextBlock _lblProxyDetail;
        private readonly TextBox _tbReport;
        private NetworkDiagnosticReport _lastReport;
        private bool _updatingToggle;

        public NetworkPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("网络管理",
                "全局透明代理开关与连接状态，以及本地服务连通性诊断（不修改 Windows 防火墙或 v2rayN / Clash 配置）"));

            var gpCard = new StackPanel();
            gpCard.Children.Add(UiHelpers.SectionTitle("全局代理"));

            _ckGlobalProxy = new CheckBox
            {
                Content = "全局代理（全部外网 TCP / UDP / DNS 走宿主机 v2rayN 或 Clash Verge Rev，断开即阻断外网防直连）",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 2, 0, 10),
                VerticalAlignment = VerticalAlignment.Center
            };
            _ckGlobalProxy.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");
            _ckGlobalProxy.Checked += (_, __) => OnGlobalProxyToggled(true);
            _ckGlobalProxy.Unchecked += (_, __) => OnGlobalProxyToggled(false);
            gpCard.Children.Add(_ckGlobalProxy);

            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            statusRow.Children.Add(UiHelpers.MutedText("连接状态：", 12.5));
            _lblProxyStatus = UiHelpers.PrimaryText("检测中...", 12.5, FontWeights.SemiBold);
            statusRow.Children.Add(_lblProxyStatus);
            gpCard.Children.Add(statusRow);

            _lblProxyDetail = UiHelpers.MutedText("", 12);
            gpCard.Children.Add(_lblProxyDetail);
            root.Children.Add(UiHelpers.Card(gpCard));

            var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            btns.Children.Add(UiHelpers.ActionButton("🔄 立即刷新连接与端口状态", RefreshDiagnostics, primary: true));
            btns.Children.Add(UiHelpers.ActionButton("📄 导出网络诊断报告", OnExport));
            root.Children.Add(btns);

            var sp = new StackPanel();
            sp.Children.Add(UiHelpers.SectionTitle("实时网络与本地服务诊断结果"));
            _tbReport = UiHelpers.StyledTextBox("", readOnly: true);
            _tbReport.AcceptsReturn = true;
            _tbReport.Height = 290;
            _tbReport.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _tbReport.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            sp.Children.Add(_tbReport);
            root.Children.Add(UiHelpers.Card(sp));

            var note = new StackPanel();
            note.Children.Add(UiHelpers.SectionTitle("使用说明"));
            note.Children.Add(UiHelpers.MutedText(
                "• 开启「全局代理」后，macOS 无需配置系统代理、无需安装代理客户端，全部外网 TCP/UDP/QUIC/DNS 均透明经宿主机代理转发。\n" +
                "• 宿主机代理断开时，外网流量将被立即阻断不会直连；宿主机代理恢复后自动恢复联网。\n" +
                "• 10.0.2.2 本地通信（剪贴板、文件拖拽、Guest Agent、WebDAV、MIDI）始终直通宿主机，不受代理开关或断连影响。", 12));
            root.Children.Add(UiHelpers.Card(note));

            Content = UiHelpers.ScrollPage(root);
            RefreshDiagnostics();
        }

        private void OnGlobalProxyToggled(bool enabled)
        {
            if (_updatingToggle) return;
            try
            {
                var rt = _app.ActiveAdapter.Runtime;
                if (!rt.Manifest.Capabilities.GlobalProxy)
                {
                    _showBanner($"当前 Core 版本 {rt.Manifest.Id} 不支持全局透明代理，请切换至 Core v0.8.3+。");
                    RefreshGlobalProxyStatus();
                    return;
                }
                _app.ActiveAdapter.SetGlobalProxy(enabled);
                bool running = VmIdentityService.TryGetActiveSession(rt.TiWorkPath, out _);
                _showBanner(enabled
                    ? (running ? "已开启全局代理配置（当前虚拟机运行中，将在下次启动生效）。" : "已开启全局代理（启动虚拟机后全部外网流量将走宿主机代理）。")
                    : (running ? "已关闭全局代理配置（当前虚拟机运行中，将在下次启动恢复直连 NAT）。" : "已关闭全局代理（将使用普通 QEMU NAT 直连）。"));
                RefreshDiagnostics();
            }
            catch (Exception ex)
            {
                _showBanner($"切换全局代理失败：{ex.Message}");
                RefreshGlobalProxyStatus();
            }
        }

        public void RefreshGlobalProxyStatus()
        {
            var gp = _app.Network.ReadGlobalProxyLiveStatus(_app.ActiveAdapter);
            ApplyGlobalProxyUi(gp);
        }

        private void ApplyGlobalProxyUi(GlobalProxyLiveStatus gp)
        {
            _updatingToggle = true;
            try
            {
                bool canEdit = _app.ActiveAdapter != null
                    && !_app.ActiveAdapter.Runtime.Manifest.IsReadOnlyBaseline
                    && _app.ActiveAdapter.Runtime.Manifest.AllowEditConfig
                    && gp.Supported;
                _ckGlobalProxy.IsEnabled = canEdit;
                _ckGlobalProxy.IsChecked = gp.Supported && gp.Enabled;
            }
            finally
            {
                _updatingToggle = false;
            }

            _lblProxyStatus.Text = gp.StatusBadge;
            if (gp.State == "connected" || gp.State == "ready_connected")
                _lblProxyStatus.SetResourceReference(TextBlock.ForegroundProperty, "Success");
            else if (gp.State == "blocked_proxy_down" || gp.State == "ready_proxy_down")
                _lblProxyStatus.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            else
                _lblProxyStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

            _lblProxyDetail.Text = gp.Detail;
        }

        public void RefreshDiagnostics()
        {
            _lastReport = _app.Network.RunDiagnostics(_app.ActiveAdapter);
            ApplyGlobalProxyUi(_lastReport.GlobalProxyStatus);
            _tbReport.Text = _app.Network.BuildReportText(_lastReport);
        }

        private void OnExport()
        {
            if (_lastReport == null) RefreshDiagnostics();
            var dlg = new SaveFileDialog
            {
                FileName = $"svmetal-network-diag-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                Filter = "文本文件 (*.txt)|*.txt"
            };
            if (dlg.ShowDialog() == true)
            {
                File.WriteAllText(dlg.FileName, _app.Network.BuildReportText(_lastReport), new UTF8Encoding(false));
                _showBanner($"已导出网络诊断报告：{dlg.FileName}");
            }
        }
    }
}
