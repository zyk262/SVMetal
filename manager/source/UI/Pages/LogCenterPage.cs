using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.UI.Pages
{
    public class LogCenterPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly ComboBox _cbSource, _cbLevel, _cbRun;
        private readonly TextBox _tbSearch, _tbLogs;
        private readonly CheckBox _ckAutoScroll;
        private List<LogEntry> _allEntries = new List<LogEntry>();

        public LogCenterPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var grid = new Grid { Margin = new Thickness(22, 18, 22, 18) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = UiHelpers.PageHeader("日志中心",
                "统一聚合 Manager / QEMU / Reims / Vulkan / 安全监控 / 剪贴板 / 拖拽 / WebDAV / MIDI / 音频 / WATCHDOG 日志（已自动脱敏敏感令牌）");
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            // Toolbar
            var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            _cbSource = UiHelpers.StyledCombo(LogCenterService.AllSources);
            _cbSource.MinWidth = 115; _cbSource.SelectedIndex = 0; _cbSource.Margin = new Thickness(0, 0, 8, 6);
            _cbSource.SelectionChanged += (_, __) => RenderFiltered();

            _cbLevel = UiHelpers.StyledCombo("全部级别", "INFO", "WARN", "ERROR");
            _cbLevel.MinWidth = 100; _cbLevel.SelectedIndex = 0; _cbLevel.Margin = new Thickness(0, 0, 8, 6);
            _cbLevel.SelectionChanged += (_, __) => RenderFiltered();

            _cbRun = UiHelpers.StyledCombo("最近运行会话");
            _cbRun.MinWidth = 190; _cbRun.SelectedIndex = 0; _cbRun.Margin = new Thickness(0, 0, 8, 6);
            _cbRun.SelectionChanged += (_, __) => ReloadLogs();

            _tbSearch = UiHelpers.StyledTextBox("");
            _tbSearch.Width = 175; _tbSearch.Margin = new Thickness(0, 0, 8, 6);
            _tbSearch.ToolTip = "关键词搜索";
            _tbSearch.TextChanged += (_, __) => RenderFiltered();

            _ckAutoScroll = new CheckBox { Content = "实时滚动", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 10, 6) };
            _ckAutoScroll.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");

            bar.Children.Add(_cbSource);
            bar.Children.Add(_cbLevel);
            bar.Children.Add(_cbRun);
            bar.Children.Add(_tbSearch);
            bar.Children.Add(_ckAutoScroll);
            bar.Children.Add(UiHelpers.ActionButton("🔄 刷新", ReloadLogs, primary: true));
            bar.Children.Add(UiHelpers.ActionButton("📄 导出筛选日志", OnExport));
            bar.Children.Add(UiHelpers.ActionButton("📦 一键生成诊断包 (ZIP)", OnDiagZip));
            bar.Children.Add(UiHelpers.ActionButton("📂 打开日志目录", OnOpenDir));
            Grid.SetRow(bar, 1);
            grid.Children.Add(bar);

            _tbLogs = UiHelpers.StyledTextBox("", readOnly: true);
            _tbLogs.AcceptsReturn = true;
            _tbLogs.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            _tbLogs.FontSize = 11.8;
            _tbLogs.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _tbLogs.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            Grid.SetRow(_tbLogs, 2);
            grid.Children.Add(_tbLogs);

            Content = grid;
            RefreshRunList();
        }

        public void RefreshRunList()
        {
            _cbRun.Items.Clear();
            _cbRun.Items.Add("最近运行会话");
            foreach (string d in _app.ActiveAdapter.ListRunDirs().Take(25))
                _cbRun.Items.Add(Path.GetFileName(d));
            _cbRun.SelectedIndex = 0;
            ReloadLogs();
        }

        public void ReloadLogs()
        {
            string runDir = null;
            if (_cbRun.SelectedIndex > 0 && _cbRun.SelectedItem is string name)
                runDir = Path.Combine(_app.ActiveAdapter.Runtime.TiWorkPath, "runs", name);
            _allEntries = _app.LogCenter.CollectLogsForRun(_app.ActiveAdapter, runDir);
            RenderFiltered();
        }

        private IEnumerable<LogEntry> Filtered()
        {
            string src = _cbSource.SelectedItem as string ?? "全部";
            string lvl = _cbLevel.SelectedItem as string ?? "全部级别";
            string kw = (_tbSearch.Text ?? "").Trim();

            return _allEntries.Where(e =>
                (src == "全部" || string.Equals(e.Source, src, StringComparison.OrdinalIgnoreCase)) &&
                (lvl == "全部级别" || string.Equals(e.Level, lvl, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(kw) || e.Message.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0 || e.Source.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private void RenderFiltered()
        {
            var items = Filtered().Take(600).Select(e => $"{e.Timestamp:yyyy-MM-dd HH:mm:ss} [{e.Level,-5}] [{e.Source}] {e.Message}");
            _tbLogs.Text = string.Join(Environment.NewLine, items);
            if (_ckAutoScroll.IsChecked == true) _tbLogs.ScrollToHome();
        }

        private void OnExport()
        {
            var dlg = new SaveFileDialog { FileName = $"svmetal-logs-{DateTime.Now:yyyyMMdd-HHmmss}.log", Filter = "日志文件 (*.log)|*.log" };
            if (dlg.ShowDialog() == true)
            {
                _app.LogCenter.ExportFilteredLogs(dlg.FileName, Filtered());
                _showBanner($"已导出日志至 {dlg.FileName}");
            }
        }

        private void OnDiagZip()
        {
            var sec = _app.Security.RunFullAudit(_app.ActiveAdapter, _app.Telemetry.Latest, false);
            var net = _app.Network.RunDiagnostics(_app.ActiveAdapter);
            string outDir = Path.Combine(_app.ManagerRoot, "logs");
            string zip = _app.LogCenter.CreateDiagnosticBundle(_app.ActiveAdapter, sec, net, outDir);
            _showBanner($"已生成脱敏诊断包：{zip}");
            Process.Start("explorer.exe", $"/select,\"{zip}\"");
        }

        private void OnOpenDir()
        {
            string d = Path.Combine(_app.ManagerRoot, "logs");
            if (Directory.Exists(d)) Process.Start("explorer.exe", d);
        }
    }
}
