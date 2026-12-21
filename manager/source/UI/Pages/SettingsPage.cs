using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SVMetalManager.UI.Pages
{
    public class SettingsPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly ComboBox _cbTheme, _cbInterval;
        private readonly CheckBox _ckMinTray;
        private readonly TextBox _tbProxyHost, _tbProxyPort;

        public SettingsPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("系统设置",
                "SVMetal Manager 主题外观、系统托盘行为、遥测频率与桌面集成配置"));

            var sp = new StackPanel();
            sp.Children.Add(UiHelpers.SectionTitle("界面与运行偏好"));

            _cbTheme = UiHelpers.StyledCombo("深色主题 (Dark)", "浅色主题 (Light)");
            _cbTheme.SelectedIndex = string.Equals(_app.Config.Theme, "Light", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _cbTheme.SelectionChanged += (_, __) =>
            {
                bool dark = _cbTheme.SelectedIndex == 0;
                ThemeManager.Apply(dark);
                _app.Config.Theme = dark ? "Dark" : "Light";
            };

            _cbInterval = UiHelpers.StyledCombo("500 ms", "1000 ms", "2000 ms", "5000 ms");
            _cbInterval.SelectedIndex = _app.Config.TelemetryIntervalMs <= 500 ? 0 : _app.Config.TelemetryIntervalMs <= 1000 ? 1 : _app.Config.TelemetryIntervalMs <= 2000 ? 2 : 3;

            _ckMinTray = new CheckBox
            {
                Content = "点击关闭按钮时最小化至系统托盘（无论是否退出管理器，均不会关闭正在运行的虚拟机或安全监控）",
                IsChecked = _app.Config.MinimizeToTrayOnClose,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            _ckMinTray.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");

            _tbProxyHost = UiHelpers.StyledTextBox(_app.Config.ProxyHost);
            _tbProxyPort = UiHelpers.StyledTextBox(_app.Config.ProxyPort.ToString());

            sp.Children.Add(UiHelpers.KeyValueRow("界面主题（实时切换）", _cbTheme, "适配 175% 高 DPI"));
            sp.Children.Add(UiHelpers.KeyValueRow("遥测采样间隔", _cbInterval));
            sp.Children.Add(UiHelpers.KeyValueRow("系统托盘行为", _ckMinTray));
            sp.Children.Add(UiHelpers.KeyValueRow("代理检测地址（只读检测）", _tbProxyHost, "仅用于网络诊断页测试连通性，绝不修改宿主机代理配置"));
            sp.Children.Add(UiHelpers.KeyValueRow("代理检测端口", _tbProxyPort));

            var btns = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            btns.Children.Add(UiHelpers.ActionButton("💾 保存管理器设置", OnSave, primary: true));
            sp.Children.Add(btns);
            root.Children.Add(UiHelpers.Card(sp));

            var about = new StackPanel();
            about.Children.Add(UiHelpers.SectionTitle("关于 SVMetal Manager"));
            about.Children.Add(UiHelpers.MutedText(
                $"产品版本：SVMetal Manager v{_app.Config.ManagerVersion}（独立产品分支，与 SVMetal Core 独立版本控制）\n" +
                $"技术架构：C# WPF (.NET Framework 4.8 x64, Per-Monitor V2 DPI Awareness, Medium Integrity asInvoker)\n" +
                $"项目根目录：{_app.Config.SvmetalRoot}\n" +
                $"管理器目录：{_app.ManagerRoot}\n" +
                $"锁定硬件：{_app.Config.AllowedGpuName} ({_app.Config.AllowedGpuPciId}, {_app.Config.AllowedGpuUuid})", 12));
            root.Children.Add(UiHelpers.Card(about));

            Content = UiHelpers.ScrollPage(root);
        }

        private void OnSave()
        {
            int[] vals = { 500, 1000, 2000, 5000 };
            _app.Config.Theme = _cbTheme.SelectedIndex == 0 ? "Dark" : "Light";
            _app.Config.TelemetryIntervalMs = vals[Math.Max(0, _cbInterval.SelectedIndex)];
            _app.Config.MinimizeToTrayOnClose = _ckMinTray.IsChecked == true;
            _app.Config.ProxyHost = string.IsNullOrWhiteSpace(_tbProxyHost.Text) ? "127.0.0.1" : _tbProxyHost.Text.Trim();
            if (int.TryParse(_tbProxyPort.Text, out int port) && port >= 1 && port <= 65535) _app.Config.ProxyPort = port;
            _app.Telemetry.SetInterval(_app.Config.TelemetryIntervalMs);
            _app.SaveConfig();
            _showBanner("管理器设置已保存。");
        }
    }
}
