using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SVMetalManager.Models;

namespace SVMetalManager.UI.Pages
{
    public class GuestEnhancementPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;

        private readonly TextBlock _lblHubStatus;
        private readonly TextBlock _lblAgentConn;
        private readonly TextBlock _lblProxyLive;
        private readonly CheckBox _ckAutoStart;
        private readonly CheckBox _ckPairing;
        private readonly CheckBox _ckProxyAuto;
        private readonly TextBox _tbProxyPort;
        private readonly StackPanel _compListHost;
        private readonly ListBox _listCmds;

        private readonly Dictionary<string, (CheckBox ck, TextBlock badge, TextBlock err)> _compRows =
            new Dictionary<string, (CheckBox, TextBlock, TextBlock)>(StringComparer.OrdinalIgnoreCase);

        private bool _loadingUi;

        public GuestEnhancementPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("客体增强（统一内置管理）",
                "通过 Manager 内置统一客体代理自动管理 macOS 剪贴板、拖拽、代理、共享文件夹、MIDI 与实时遥测（日常使用无需打开终端）"));

            // 1. Hub & Agent Connection Status + Quick Actions
            var top = new StackPanel();
            top.Children.Add(UiHelpers.SectionTitle("统一客体管理代理状态"));
            _lblHubStatus = UiHelpers.PrimaryText("", 12.8, FontWeights.SemiBold);
            _lblAgentConn = UiHelpers.MutedText("", 12);
            _lblAgentConn.Margin = new Thickness(0, 4, 0, 10);
            top.Children.Add(_lblHubStatus);
            top.Children.Add(_lblAgentConn);

            var topBtns = new WrapPanel();
            topBtns.Children.Add(UiHelpers.ActionButton("🔄 立即同步配置至客体", () =>
            {
                SavePreferencesFromUi();
                var r = _app.GuestHub.EnqueueWhitelistedCommand("sync_config");
                _showBanner(r.message);
                RefreshView();
            }, primary: true));
            topBtns.Children.Add(UiHelpers.ActionButton("🩺 自动诊断与一键修复", OnAutoDiagnoseAndRepair));
            topBtns.Children.Add(UiHelpers.ActionButton("📦 校验更新客体组件 (SHA-256)", () =>
            {
                var r = _app.GuestHub.EnqueueWhitelistedCommand("update_bundle");
                _showBanner(r.message);
                RefreshView();
            }));
            topBtns.Children.Add(UiHelpers.ActionButton("💓 立即探测代理心跳 (Ping)", () =>
            {
                var r = _app.GuestHub.EnqueueWhitelistedCommand("ping");
                _showBanner(r.message);
                RefreshView();
            }));
            topBtns.Children.Add(UiHelpers.ActionButton("💿 打开工具 ISO 目录", OnOpenToolsIsoDir));
            top.Children.Add(topBtns);

            var optRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            _ckAutoStart = MakeCheck("macOS 登录后自动启动并连接 Windows Manager");
            _ckAutoStart.Margin = new Thickness(0, 0, 18, 0);
            _ckAutoStart.Click += (_, __) => { SavePreferencesFromUi(); };
            _ckPairing = MakeCheck("允许本地环回安全配对 (/api/v1/pair，首次图形化安装时使用)");
            _ckPairing.Click += (_, __) => { SavePreferencesFromUi(); };
            optRow.Children.Add(_ckAutoStart);
            optRow.Children.Add(_ckPairing);
            top.Children.Add(optRow);
            root.Children.Add(UiHelpers.Card(top));

            // 2. First-time Zero-Terminal Graphical Install Guide
            var installCard = new StackPanel();
            installCard.Children.Add(UiHelpers.SectionTitle("首次图形化一键安装引导（免终端 · 不关闭 SIP · 零 Xcode CLT）"));
            installCard.Children.Add(UiHelpers.MutedText(
                "1. 在「虚拟机配置」中开启「NAT 网络」与「只读辅助工具 ISO (svmetal-tools-v080.iso)」并启动 macOS。\n" +
                "2. 在 macOS 桌面或 Finder 左侧打开光盘卷「SVMETAL_TOOLS」，直接双击「Install SVMetal Agent.app」。\n" +
                "3. 在原生 macOS 弹窗中点击「立即安装」（若 macOS 请求系统权限或代理授权，请按弹窗提示确认，绝不绕过系统安全机制）。\n" +
                "4. 安装完成后代理将自动配对本管理器，此后所有增强组件启停、代理同步与版本校验更新均可在此页一键管理。", 12));
            root.Children.Add(UiHelpers.Card(installCard));

            // 3. local proxy Network Proxy Automation Card
            var px = new StackPanel();
            px.Children.Add(UiHelpers.SectionTitle("网络代理自动同步（本地代理兼容 · 只读检测）"));
            _lblProxyLive = UiHelpers.PrimaryText("", 12.2, FontWeights.SemiBold);
            _lblProxyLive.Margin = new Thickness(0, 0, 0, 8);
            px.Children.Add(_lblProxyLive);

            var pxRow = new WrapPanel();
            _ckProxyAuto = MakeCheck("自动检测 Windows 宿主本地代理活跃端口（可选，按需开启，端口变化自动同步）");
            _ckProxyAuto.Margin = new Thickness(0, 0, 16, 6);
            _ckProxyAuto.Click += (_, __) => { SavePreferencesFromUi(); _app.GuestHub.ProbeLocalProxyOnce(); RefreshView(); };
            pxRow.Children.Add(_ckProxyAuto);
            px.Children.Add(pxRow);

            _tbProxyPort = UiHelpers.StyledTextBox("0");
            _tbProxyPort.Width = 100;
            var pxPortRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            pxPortRow.Children.Add(_tbProxyPort);
            var savePxBtn = UiHelpers.ActionButton("保存端口并检测", () =>
            {
                if (int.TryParse(_tbProxyPort.Text, out int p) && p >= 1 && p <= 65535)
                {
                    _app.Config.ProxyPort = p;
                    _app.SaveConfig();
                    _app.GuestHub.ProbeLocalProxyOnce();
                    _showBanner($"已更新目标代理端口为 {p} 并执行只读可达性检测。");
                    RefreshView();
                }
                else
                {
                    _showBanner("代理端口无效（需为 1–65535）。");
                }
            });
            savePxBtn.Margin = new Thickness(8, 0, 0, 0);
            pxPortRow.Children.Add(savePxBtn);
            px.Children.Add(UiHelpers.KeyValueRow("默认/手动代理端口", pxPortRow, "关闭代理时客体将自动恢复原有 macOS 系统代理设置；绝不修改 Windows 全局代理、防火墙或宿主机代理配置 配置"));
            root.Children.Add(UiHelpers.Card(px));

            // 4. Per-component unified matrix (strictly distinguishing Configured vs Installed vs Running vs Connected)
            var compCard = new StackPanel();
            compCard.Children.Add(UiHelpers.SectionTitle("增强组件统一管理（严格区分：配置启用 / 客体已安装 / 实际运行 / 连接状态）"));
            _compListHost = new StackPanel();
            BuildComponentRows();
            compCard.Children.Add(_compListHost);
            root.Children.Add(UiHelpers.Card(compCard));

            // 5. Recent Whitelisted Command Execution Log
            var cmdCard = new StackPanel();
            cmdCard.Children.Add(UiHelpers.SectionTitle("安全白名单命令记录（仅允许预定义操作，严禁任意远程 Shell 执行）"));
            _listCmds = new ListBox
            {
                Height = 130,
                BorderThickness = new Thickness(1),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 11.5
            };
            _listCmds.SetResourceReference(ListBox.BackgroundProperty, "BgInput");
            _listCmds.SetResourceReference(ListBox.ForegroundProperty, "TextPrimary");
            _listCmds.SetResourceReference(ListBox.BorderBrushProperty, "BorderSubtle");
            cmdCard.Children.Add(_listCmds);
            root.Children.Add(UiHelpers.Card(cmdCard));

            Content = UiHelpers.ScrollPage(root);
            RefreshView();
        }

        private static CheckBox MakeCheck(string text)
        {
            var ck = new CheckBox { Content = text, FontSize = 12.2, VerticalAlignment = VerticalAlignment.Center };
            ck.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");
            return ck;
        }

        private void BuildComponentRows()
        {
            var items = new (string id, string title, string note)[]
            {
                ("svclip",      "双向剪贴板 (SVClip)",          "纯文本双向同步（零明文日志，热修复 hotfix.1 已内置）"),
                ("svdrop",      "文件拖拽接收 (SVDrop)",        "Windows -> macOS 拖拽自动流式接收与 SHA-256 校验"),
                ("svproxy",     "网络代理自动同步 (SVProxy)",   "自动同步 Windows 宿主本地代理至 macOS，关闭时恢复原设置"),
                ("svshare",     "共享文件夹 (SVShare · 按需)",   "本地 WebDAV 双向共享挂载，默认按需启用"),
                ("svmidi",      "CoreMIDI 桥接 (SVMIDI · 按需)", "RTP-MIDI 本地桥接管理，默认按需启用"),
                ("svtelemetry", "客体实时遥测 (SVTelemetry)",   "低开销采集真实 macOS CPU/内存/磁盘/网络/分辨率/音频")
            };

            foreach (var it in items)
            {
                var rowBorder = new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(4, 8, 4, 8)
                };
                rowBorder.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel();
                var ck = MakeCheck(it.title);
                ck.FontWeight = FontWeights.SemiBold;
                string compId = it.id;
                ck.Click += (_, __) => OnComponentToggle(compId);
                left.Children.Add(ck);
                left.Children.Add(UiHelpers.MutedText(it.note, 11));
                Grid.SetColumn(left, 0);
                g.Children.Add(left);

                var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
                var badge = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 11.8, TextWrapping = TextWrapping.Wrap };
                badge.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                var err = UiHelpers.MutedText("最近错误：无", 11);
                mid.Children.Add(badge);
                mid.Children.Add(err);
                Grid.SetColumn(mid, 1);
                g.Children.Add(mid);

                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var bStart = UiHelpers.ActionButton("启动", () => TriggerServiceAction(compId, "start"));
                var bStop  = UiHelpers.ActionButton("停止", () => TriggerServiceAction(compId, "stop"));
                var bFix   = UiHelpers.ActionButton("修复", () => TriggerServiceAction(compId, "repair"));
                bStart.Padding = new Thickness(9, 4, 9, 4);
                bStop.Padding  = new Thickness(9, 4, 9, 4);
                bFix.Padding   = new Thickness(9, 4, 9, 4);
                right.Children.Add(bStart);
                right.Children.Add(bStop);
                right.Children.Add(bFix);
                Grid.SetColumn(right, 2);
                g.Children.Add(right);

                rowBorder.Child = g;
                _compListHost.Children.Add(rowBorder);
                _compRows[it.id] = (ck, badge, err);
            }
        }

        private void OnComponentToggle(string compId)
        {
            if (_loadingUi) return;
            SavePreferencesFromUi();
            var r = _app.GuestHub.EnqueueWhitelistedCommand("sync_config");
            _showBanner($"已保存组件「{compId}」配置期望，{r.message}");
            RefreshView();
        }

        private void TriggerServiceAction(string compId, string action)
        {
            var r = _app.GuestHub.EnqueueWhitelistedCommand("service_action", compId, action);
            _showBanner(r.message);
            RefreshView();
        }

        private void OnAutoDiagnoseAndRepair()
        {
            _app.GuestHub.ProbeLocalProxyOnce();
            var snap = _app.GuestHub.GetSnapshotCopy();
            if (!snap.Connected)
            {
                _showBanner("客体统一代理尚未连接：请确认已启动 macOS + 开启 NAT 网络，并在 Finder 双击 SVMETAL_TOOLS 中的「Install SVMetal Agent.app」。");
                RefreshView();
                return;
            }
            int repaired = 0;
            foreach (var kv in snap.Components)
            {
                var c = kv.Value;
                if (c.ConfiguredEnabled && !c.Running && c.Id != "svmidi" && c.Id != "svtelemetry")
                {
                    _app.GuestHub.EnqueueWhitelistedCommand("service_action", c.Id, "repair");
                    repaired++;
                }
            }
            _app.GuestHub.EnqueueWhitelistedCommand("sync_config");
            _app.GuestHub.EnqueueWhitelistedCommand("collect_telemetry");
            _showBanner(repaired > 0
                ? $"自动诊断发现 {repaired} 个已启用但未运行的组件，已下发修复与配置同步命令。"
                : "自动诊断完成：所有已启用组件状态正常，已下发最新配置与遥测刷新。");
            RefreshView();
        }

        private void OnOpenToolsIsoDir()
        {
            string iso = _app.ActiveAdapter?.Runtime?.ToolsIsoPath ?? "";
            string dir = string.IsNullOrEmpty(iso) ? "" : Path.GetDirectoryName(iso);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Process.Start("explorer.exe", dir);
            else
                _showBanner("当前 Core 未配置工具 ISO 目录，请先切换至 Core v0.8.0。");
        }

        private void SavePreferencesFromUi()
        {
            if (_loadingUi) return;
            _app.Config.GuestAutoStart = _ckAutoStart.IsChecked == true;
            _app.Config.GuestPairingEnabled = _ckPairing.IsChecked == true;
            _app.Config.ProxyAutoDetect = _ckProxyAuto.IsChecked == true;
            _app.Config.GuestWantClipboard = _compRows["svclip"].ck.IsChecked == true;
            _app.Config.GuestWantDragDrop = _compRows["svdrop"].ck.IsChecked == true;
            _app.Config.GuestWantProxy = _compRows["svproxy"].ck.IsChecked == true;
            _app.Config.GuestWantFileShare = _compRows["svshare"].ck.IsChecked == true;
            _app.Config.GuestWantMidi = _compRows["svmidi"].ck.IsChecked == true;
            _app.Config.GuestWantTelemetry = _compRows["svtelemetry"].ck.IsChecked == true;
            _app.SaveConfig();
        }

        public void RefreshView()
        {
            _loadingUi = true;
            try
            {
                var hub = _app.GuestHub;
                var snap = hub.GetSnapshotCopy();

                _lblHubStatus.Text = hub.IsRunning
                    ? $"Windows 环回管理中心：在线 (http://127.0.0.1:{hub.ListeningPort} · 令牌鉴权 · 仅本地环回)"
                    : $"Windows 环回管理中心：未启动 ({hub.LastListenError})";
                _lblHubStatus.SetResourceReference(TextBlock.ForegroundProperty, hub.IsRunning ? "Success" : "Warn");

                _lblAgentConn.Text = snap.Connected
                    ? $"macOS 客体代理：已连接 (Agent v{snap.AgentVersion} · {snap.MacosVersion} · 最近心跳 {snap.LastHeartbeat:HH:mm:ss})"
                    : "macOS 客体代理：未连接（请先启动虚拟机并在 macOS 中双击 SVMETAL_TOOLS/Install SVMetal Agent.app；未连接时所有运行状态均如实显示 N/A）";

                _lblProxyLive.Text = $"宿主代理只读检测：{hub.ProxyDetectNote}";
                _ckAutoStart.IsChecked = _app.Config.GuestAutoStart;
                _ckPairing.IsChecked = _app.Config.GuestPairingEnabled;
                _ckProxyAuto.IsChecked = _app.Config.ProxyAutoDetect;
                if (!_tbProxyPort.IsFocused) _tbProxyPort.Text = _app.Config.ProxyPort.ToString();

                foreach (var kv in _compRows)
                {
                    if (!snap.Components.TryGetValue(kv.Key, out GuestComponentStatus st)) continue;
                    kv.Value.ck.IsChecked = st.ConfiguredEnabled;
                    string cfgTxt = st.ConfiguredEnabled ? "配置:已启用" : "配置:已关闭";
                    string insTxt = snap.Connected ? (st.Installed ? "已安装" : "未安装") : "安装:N/A";
                    string runTxt = snap.Connected ? (st.Running ? $"运行中(PID={st.Pid})" : "未运行") : "运行:N/A";
                    string conTxt = snap.Connected ? (st.Connected ? "已连接" : "未连接") : "连接:N/A";
                    kv.Value.badge.Text = $"{cfgTxt}  |  {insTxt}  |  {runTxt}  |  {conTxt}  |  版本: {st.Version}  ({st.State})";
                    kv.Value.err.Text = $"最近错误：{st.LastError}";
                }

                _listCmds.Items.Clear();
                foreach (var rec in hub.GetCommandHistory().Take(15))
                {
                    string st = rec.Completed ? (rec.Ok ? "OK" : "FAIL") : "PENDING";
                    _listCmds.Items.Add($"[{rec.EnqueuedAt:HH:mm:ss}] {rec.Id} | {rec.Op} {rec.Component} {rec.Action} -> {st}: {rec.Message}");
                }
                if (_listCmds.Items.Count == 0)
                    _listCmds.Items.Add("（尚未下发任何白名单管理命令）");
            }
            finally
            {
                _loadingUi = false;
            }
        }
    }
}
