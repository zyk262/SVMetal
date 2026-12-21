using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SVMetalManager.UI.Pages
{
    public class VersionPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly StackPanel _listPanel;

        public VersionPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("版本管理",
                "自动识别 SVMetal Core 适配器与运行能力（关机状态下自由切换；未来 v0.8.0+ 仅需新增适配器 JSON 即可接入）"));

            var topBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            topBar.Children.Add(UiHelpers.ActionButton("🔄 重新扫描 Core 版本与适配器", () => { _app.RefreshAdapters(); RefreshList(); _showBanner("已重新扫描所有 Core 版本适配器。"); }, primary: true));
            topBar.Children.Add(UiHelpers.ActionButton("📂 打开适配器目录 (manager\\adapters)", () =>
            {
                string d = Path.Combine(_app.ManagerRoot, "adapters");
                if (Directory.Exists(d)) Process.Start("explorer.exe", d);
            }));
            root.Children.Add(topBar);

            _listPanel = new StackPanel();
            root.Children.Add(_listPanel);
            Content = UiHelpers.ScrollPage(root);
            RefreshList();
        }

        public void RefreshList()
        {
            _listPanel.Children.Clear();
            foreach (var ad in _app.Adapters)
            {
                var rt = ad.Runtime;
                var m = rt.Manifest;
                bool isCurrent = _app.ActiveAdapter != null && _app.ActiveAdapter.Runtime.Manifest.Id == m.Id;

                var sp = new StackPanel();
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
                titleRow.Children.Add(UiHelpers.PrimaryText(m.DisplayName, 14.5, FontWeights.Bold));
                if (isCurrent) titleRow.Children.Add(UiHelpers.Badge("当前选中", "Accent"));
                if (m.IsReadOnlyBaseline) titleRow.Children.Add(UiHelpers.Badge("冻结基线·只读", "Success"));
                if (!rt.IsInstalled) titleRow.Children.Add(UiHelpers.Badge("预留模板·未安装", "Warn"));
                if (rt.HasStopLock) titleRow.Children.Add(UiHelpers.Badge("STOP 安全锁定", "Danger"));
                sp.Children.Add(titleRow);

                sp.Children.Add(UiHelpers.MutedText(
                    $"版本号：{m.Version}  |  发布日期：{m.ReleaseDate}  |  验收状态：{m.AcceptanceStatus}\n" +
                    $"运行目录：{rt.RootPath}\n" +
                    $"磁盘位置：{rt.DiskPath}（{(rt.DiskReady ? "已就绪" : "按需未复制")}）  |  完整性：{rt.IntegritySummary}", 11.8));

                if (m.Features.Count > 0)
                {
                    var feat = UiHelpers.MutedText("主要特性：" + string.Join(" · ", m.Features), 11.5);
                    feat.Margin = new Thickness(0, 4, 0, 8);
                    sp.Children.Add(feat);
                }

                var btns = new WrapPanel();
                string id = m.Id;
                if (!isCurrent && rt.IsInstalled)
                {
                    btns.Children.Add(UiHelpers.ActionButton(m.IsReadOnlyBaseline ? "仅只读查看此基线" : "切换为此 Core 版本", () =>
                    {
                        var r = _app.SwitchCoreVersion(id);
                        _showBanner(r.message);
                        RefreshList();
                    }, primary: !m.IsReadOnlyBaseline));
                }
                if (rt.IsInstalled)
                {
                    btns.Children.Add(UiHelpers.ActionButton("打开目录", () => Process.Start("explorer.exe", rt.RootPath)));
                }
                sp.Children.Add(btns);

                var card = UiHelpers.Card(sp);
                if (isCurrent) card.SetResourceReference(Border.BorderBrushProperty, "Accent");
                _listPanel.Children.Add(card);
            }
        }
    }
}
