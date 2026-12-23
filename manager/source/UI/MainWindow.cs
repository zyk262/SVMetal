using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SVMetalManager.Models;
using SVMetalManager.UI.Pages;

namespace SVMetalManager.UI
{
    public class MainWindow : Window
    {
        private readonly AppController _app;
        private readonly TrayService _tray;
        private readonly ContentControl _pageHost;
        private readonly TextBlock _lblBanner;
        private readonly TextBlock _lblSideState;
        private readonly TextBlock _lblSideCore;
        private readonly List<(string key, Button btn)> _navButtons = new List<(string, Button)>();
        private readonly Dictionary<string, UserControl> _pages = new Dictionary<string, UserControl>();
        private readonly DispatcherTimer _transferTimer;
        private bool _forceExit;
        private string _activeKey = "overview";

        private OverviewPage _overviewPage;
        private ConfigPage _configPage;
        private GuestEnhancementPage _guestPage;
        private MonitorPage _monitorPage;
        private GraphicsDiagPage _graphicsPage;
        private AudioDiagPage _audioPage;
        private NetworkPage _networkPage;
        private TransferPage _transferPage;
        private DiskPage _diskPage;
        private VersionPage _versionPage;
        private LogCenterPage _logPage;
        private SecurityPage _securityPage;
        private SettingsPage _settingsPage;

        public MainWindow(AppController app, bool quickStartMode, bool safeMode, bool smokeTestMode)
        {
            _app = app;
            Title = $"SVMetal Manager v{app.Config.ManagerVersion} — macOS 虚拟机管理系统";
            Width = 1280;
            Height = 800;
            MinWidth = 1020;
            MinHeight = 680;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            SetResourceReference(BackgroundProperty, "BgWindow");
            SetResourceReference(ForegroundProperty, "TextPrimary");

            string icoPath = Path.Combine(app.ManagerRoot, @"assets\svmetal-manager.ico");
            if (File.Exists(icoPath))
            {
                try { Icon = new BitmapImage(new Uri(icoPath, UriKind.Absolute)); } catch { }
            }

            // Root layout: Left Sidebar (220px) + Right Content Area (Top Banner + Page Host)
            var rootGrid = new Grid();
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224) });
            rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Sidebar
            var sidebarBorder = new Border { BorderThickness = new Thickness(0, 0, 1, 0) };
            sidebarBorder.SetResourceReference(Border.BackgroundProperty, "BgSidebar");
            sidebarBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");

            var sideDock = new DockPanel { Margin = new Thickness(12, 16, 12, 14) };

            var brand = new StackPanel { Margin = new Thickness(6, 0, 6, 14) };
            var titleTb = UiHelpers.PrimaryText("SVMetal Manager", 16.5, FontWeights.Bold);
            titleTb.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            var verTb = UiHelpers.MutedText($"v{app.Config.ManagerVersion} · NVIDIA Vulkan", 11);
            brand.Children.Add(titleTb);
            brand.Children.Add(verTb);
            DockPanel.SetDock(brand, Dock.Top);
            sideDock.Children.Add(brand);

            // Bottom status chip in sidebar
            var sideFooter = new StackPanel();
            _lblSideCore = UiHelpers.PrimaryText(app.ActiveAdapter?.Runtime.Manifest.Id ?? "-", 12, FontWeights.SemiBold);
            _lblSideState = UiHelpers.MutedText(app.Lifecycle.State.ToDisplayName(), 11.5);
            sideFooter.Children.Add(_lblSideCore);
            sideFooter.Children.Add(_lblSideState);
            var footCard = UiHelpers.Card(sideFooter, new Thickness(0, 10, 0, 0), new Thickness(10, 8, 10, 8));
            DockPanel.SetDock(footCard, Dock.Bottom);
            sideDock.Children.Add(footCard);

            // 13 Navigation Items
            var navScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var navPanel = new StackPanel();
            var navItems = new (string key, string label)[]
            {
                ("overview",  "🏠  概览"),
                ("config",    "⚙  虚拟机配置"),
                ("guest",     "✨  客体增强"),
                ("monitor",   "📈  实时监控"),
                ("graphics",  "🎮  图形诊断"),
                ("audio",     "🔊  音频诊断"),
                ("network",   "🌐  网络管理"),
                ("transfer",  "📥  文件传输"),
                ("disk",      "💿  磁盘管理"),
                ("versions",  "🧩  版本管理"),
                ("logs",      "📋  日志中心"),
                ("security",  "🛡  安全中心"),
                ("settings",  "🎨  系统设置")
            };
            foreach (var it in navItems)
            {
                var b = new Button
                {
                    Content = it.label,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 1, 0, 2),
                    FontSize = 13,
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                string k = it.key;
                b.Click += (_, __) => Navigate(k);
                _navButtons.Add((k, b));
                navPanel.Children.Add(b);
            }
            navScroll.Content = navPanel;
            sideDock.Children.Add(navScroll);
            sidebarBorder.Child = sideDock;
            Grid.SetColumn(sidebarBorder, 0);
            rootGrid.Children.Add(sidebarBorder);

            // Right content area
            var rightDock = new DockPanel();
            var bannerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(18, 8, 18, 8) };
            bannerBorder.SetResourceReference(Border.BackgroundProperty, "BgCard");
            bannerBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
            var topBar = new DockPanel();
            _lblBanner = UiHelpers.MutedText("就绪 — 所有操作遵循目标 GPU UUID 隔离与独立管理员监控规范。", 12);
            _lblBanner.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(_lblBanner, Dock.Left);

            var themeBtn = UiHelpers.ActionButton("🌓 切换深/浅主题", () =>
            {
                bool next = !ThemeManager.IsDark;
                ThemeManager.Apply(next);
                _app.Config.Theme = next ? "Dark" : "Light";
                _app.SaveConfig();
                UpdateNavStyles();
            });
            themeBtn.Margin = new Thickness(8, 0, 0, 0);
            themeBtn.Padding = new Thickness(10, 4, 10, 4);
            DockPanel.SetDock(themeBtn, Dock.Right);
            topBar.Children.Add(themeBtn);
            topBar.Children.Add(_lblBanner);
            bannerBorder.Child = topBar;
            DockPanel.SetDock(bannerBorder, Dock.Top);
            rightDock.Children.Add(bannerBorder);

            _pageHost = new ContentControl();
            rightDock.Children.Add(_pageHost);
            Grid.SetColumn(rightDock, 1);
            rootGrid.Children.Add(rightDock);
            Content = rootGrid;

            // Build all 13 pages
            _overviewPage = new OverviewPage(_app, ShowBanner);
            _configPage   = new ConfigPage(_app, ShowBanner);
            _guestPage    = new GuestEnhancementPage(_app, ShowBanner);
            _monitorPage  = new MonitorPage(_app, ShowBanner);
            _graphicsPage = new GraphicsDiagPage(_app, ShowBanner);
            _audioPage    = new AudioDiagPage(_app, ShowBanner);
            _networkPage  = new NetworkPage(_app, ShowBanner);
            _transferPage = new TransferPage(_app, ShowBanner);
            _diskPage     = new DiskPage(_app, ShowBanner);
            _versionPage  = new VersionPage(_app, ShowBanner);
            _logPage      = new LogCenterPage(_app, ShowBanner);
            _securityPage = new SecurityPage(_app, ShowBanner);
            _settingsPage = new SettingsPage(_app, ShowBanner);

            _pages["overview"] = _overviewPage;
            _pages["config"]   = _configPage;
            _pages["guest"]    = _guestPage;
            _pages["monitor"]  = _monitorPage;
            _pages["graphics"] = _graphicsPage;
            _pages["audio"]    = _audioPage;
            _pages["network"]  = _networkPage;
            _pages["transfer"] = _transferPage;
            _pages["disk"]     = _diskPage;
            _pages["versions"] = _versionPage;
            _pages["logs"]     = _logPage;
            _pages["security"] = _securityPage;
            _pages["settings"] = _settingsPage;

            // System Tray (disabled during automated smoke test to avoid lingering tray icons)
            if (!smokeTestMode)
            {
                _tray = new TrayService(
                    icoPath,
                    onOpen: () => Dispatcher.Invoke(() => { Show(); WindowState = WindowState.Normal; Activate(); }),
                    onQuickStart: () => Dispatcher.Invoke(() => { Show(); Activate(); Navigate("overview"); ShowBanner("快速启动请先在概览页确认全部安全预检项后启动（不绕过任何安全检查）。"); }),
                    onSafeMode: () => Dispatcher.Invoke(() => { Show(); Activate(); Navigate("overview"); ShowBanner("安全模式请确认管理员监控在线后点击「安全模式启动 (720p)」。"); }),
                    onShutdown: () => Dispatcher.Invoke(async () => { var r = await _app.Lifecycle.RequestGracefulShutdownAsync(_app.ActiveAdapter); ShowBanner(r.message); }),
                    onExitManager: () => Dispatcher.Invoke(() => { _forceExit = true; Close(); })
                );
            }

            // Events
            _app.Telemetry.Updated += snap => Dispatcher.BeginInvoke(new Action(() => OnTelemetry(snap)));
            _app.GuestHub.GuestStateChanged += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_activeKey == "guest") _guestPage.RefreshView();
            }));
            _app.Lifecycle.StateChanged += (st, det) => Dispatcher.BeginInvoke(new Action(() =>
            {
                _lblSideState.Text = st.ToDisplayName();
                _tray?.UpdateState(st, _app.ActiveAdapter?.Runtime.Manifest.Id ?? "-");
            }));
            _app.ActiveCoreChanged += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                _lblSideCore.Text = _app.ActiveAdapter?.Runtime.Manifest.Id ?? "-";
                _overviewPage.RefreshStatic();
                _configPage.LoadFromCore();
                _guestPage.RefreshView();
                _diskPage.RefreshDisk();
                _networkPage.RefreshDiagnostics();
                _logPage.RefreshRunList();
                _securityPage.RefreshAudit();
            }));

            _transferTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _transferTimer.Tick += async (_, __) =>
            {
                if (_activeKey == "transfer") await _transferPage.RefreshTasksAsync();
                else if (_activeKey == "network") _networkPage.RefreshGlobalProxyStatus();
            };

            Closing += (s, e) =>
            {
                if (!_forceExit && !smokeTestMode && _app.Config.MinimizeToTrayOnClose)
                {
                    e.Cancel = true;
                    Hide();
                    _tray?.ShowBalloon("SVMetal Manager 已最小化至系统托盘", "关闭界面不会终止正在运行的虚拟机或安全监控。");
                }
            };
            Closed += (_, __) =>
            {
                _transferTimer.Stop();
                _tray?.Dispose();
            };

            Navigate("overview");
            _app.Telemetry.Start();
            _transferTimer.Start();

            if (quickStartMode)
            {
                Loaded += (_, __) =>
                {
                    Navigate("security");
                    _securityPage.RefreshAudit();
                    ShowBanner("快速启动入口：已为您打开安全中心执行启动前安全预检；全部阻断项通过后可在「概览」页一键启动。");
                };
            }
            else if (safeMode)
            {
                Loaded += (_, __) =>
                {
                    Navigate("overview");
                    ShowBanner("安全模式入口：就绪（720p 最小安全配置）。");
                };
            }
        }

        public void ShowBanner(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            _lblBanner.Text = $"[{DateTime.Now:HH:mm:ss}] {text}";
        }

        public void Navigate(string key)
        {
            if (!_pages.ContainsKey(key)) return;
            _activeKey = key;
            _pageHost.Content = _pages[key];
            UpdateNavStyles();

            if (key == "overview") _overviewPage.RefreshStatic();
            else if (key == "guest") _guestPage.RefreshView();
            else if (key == "network") _networkPage.RefreshDiagnostics();
            else if (key == "disk") _diskPage.RefreshDisk();
            else if (key == "versions") _versionPage.RefreshList();
            else if (key == "logs") _logPage.ReloadLogs();
            else if (key == "security") _securityPage.RefreshAudit();
            else if (key == "transfer") _ = _transferPage.RefreshTasksAsync();
        }

        public IEnumerable<string> AllPageKeys => _pages.Keys;

        private void UpdateNavStyles()
        {
            foreach (var (k, btn) in _navButtons)
            {
                bool active = k == _activeKey;
                btn.SetResourceReference(Button.BackgroundProperty, active ? "BgNavActive" : "BgSidebar");
                btn.SetResourceReference(Button.ForegroundProperty, active ? "Accent" : "TextPrimary");
                btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private void OnTelemetry(TelemetrySnapshot s)
        {
            _app.Lifecycle.ReconcileState(_app.ActiveAdapter);
            _lblSideState.Text = _app.Lifecycle.State.ToDisplayName();
            _tray?.UpdateState(_app.Lifecycle.State, _app.ActiveAdapter?.Runtime.Manifest.Id ?? "-");
            _overviewPage.UpdateTelemetry(s);
            _monitorPage.UpdateTelemetry(s);
            _graphicsPage.UpdateTelemetry(s);
            _audioPage.UpdateTelemetry(s);
        }

        public void ForceCloseForTest()
        {
            _forceExit = true;
            Close();
        }
    }
}
