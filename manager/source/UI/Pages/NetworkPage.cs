using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SVMetalManager.Models;

namespace SVMetalManager.UI.Pages
{
    public class NetworkPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBox _tbReport;
        private NetworkDiagnosticReport _lastReport;

        public NetworkPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("网络管理",
                "QEMU 用户态 NAT、虚拟网卡、宿主本地代理连通性与本地服务端口冲突检测（绝不修改 Windows 防火墙或宿主机代理配置）"));

            var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            btns.Children.Add(UiHelpers.ActionButton("🔄 立即执行网络与端口诊断", RefreshDiagnostics, primary: true));
            btns.Children.Add(UiHelpers.ActionButton("📄 导出网络诊断报告", OnExport));
            root.Children.Add(btns);

            var sp = new StackPanel();
            sp.Children.Add(UiHelpers.SectionTitle("实时网络与本地服务诊断结果"));
            _tbReport = UiHelpers.StyledTextBox("", readOnly: true);
            _tbReport.AcceptsReturn = true;
            _tbReport.Height = 310;
            _tbReport.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _tbReport.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            sp.Children.Add(_tbReport);
            root.Children.Add(UiHelpers.Card(sp));

            var note = new StackPanel();
            note.Children.Add(UiHelpers.SectionTitle("macOS 代理与本地服务接入参考"));
            note.Children.Add(UiHelpers.MutedText(
                "• 客体访问互联网：通过 QEMU SLIRP NAT (10.0.2.15/24 -> 网关 10.0.2.2 -> DNS 10.0.2.3)，不向公网暴露客体端口。\n" +
                "• 客体使用 Windows 宿主本地代理：在 macOS 运行 bash /Volumes/SVMETAL_TOOLS/network/svproxy.sh on 10.0.2.2 <PORT>。\n" +
                "• 需启停网络或切换网卡模型（virtio-net-pci / vmxnet3 / e1000-82545em）请在「虚拟机配置」页面关机修改。", 12));
            root.Children.Add(UiHelpers.Card(note));

            Content = UiHelpers.ScrollPage(root);
            RefreshDiagnostics();
        }

        public void RefreshDiagnostics()
        {
            _lastReport = _app.Network.RunDiagnostics(_app.ActiveAdapter);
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
