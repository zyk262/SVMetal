using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SVMetalManager.UI.Pages
{
    public class DiskPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBlock _txtDiskInfo;
        private readonly TextBlock _txtPoolInfo;
        private readonly TextBox _tbSnapName;
        private readonly ComboBox _cbSnaps;
        private readonly ProgressBar _pb;
        private readonly TextBlock _lblProgress;
        private CancellationTokenSource _cts;

        public DiskPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("磁盘管理与统一日用磁盘池",
                "将 57 GiB 日用 macOS 系统盘与 Core 版本目录彻底解耦，避免每次升级 Core 重复搬运；严格区分「Core 版本回退」与「客体磁盘数据回退」"));

            // Card 1: Current Core Bound Disk
            var sp = new StackPanel();
            sp.Children.Add(UiHelpers.SectionTitle("当前 Core 关联虚拟磁盘状态"));
            _txtDiskInfo = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12.2, TextWrapping = TextWrapping.Wrap };
            _txtDiskInfo.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            sp.Children.Add(_txtDiskInfo);

            var btns = new WrapPanel { Margin = new Thickness(0, 12, 0, 8) };
            btns.Children.Add(UiHelpers.ActionButton("🚀 离线零复制迁移现有日用盘 -> 统一磁盘池", OnMigrateDailyDisk, primary: true));
            btns.Children.Add(UiHelpers.ActionButton("💿 从基线冷复制全新独立磁盘 (+SHA256)", OnPrepareDisk));
            btns.Children.Add(UiHelpers.ActionButton("🔍 只读 qemu-img 完整性检查", OnCheckDisk));
            btns.Children.Add(UiHelpers.ActionButton("💾 冷备份当前磁盘", OnBackup));
            btns.Children.Add(UiHelpers.ActionButton("↩ 从冷备份恢复（需二次确认）", OnRestore, danger: true));
            btns.Children.Add(UiHelpers.ActionButton("⏹ 取消复制", () => _cts?.Cancel()));
            btns.Children.Add(UiHelpers.ActionButton("📂 打开磁盘目录", OnOpenDir));
            sp.Children.Add(btns);

            _pb = new ProgressBar { Height = 8, Maximum = 100, Value = 0, Margin = new Thickness(0, 4, 0, 4) };
            _lblProgress = UiHelpers.MutedText("无正在进行的磁盘任务。", 11.8);
            sp.Children.Add(_pb);
            sp.Children.Add(_lblProgress);
            root.Children.Add(UiHelpers.Card(sp));

            // Card 2: Unified Shared Disk Pool & Offline QCOW2 Snapshots
            var poolSp = new StackPanel();
            poolSp.Children.Add(UiHelpers.SectionTitle("统一日用磁盘池 (disks\\disks.json) 与离线 QCOW2 快照"));
            _txtPoolInfo = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
            _txtPoolInfo.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            poolSp.Children.Add(_txtPoolInfo);

            var snapRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
            _tbSnapName = UiHelpers.StyledTextBox("pre-v080-" + DateTime.Now.ToString("yyyyMMdd"));
            _tbSnapName.Width = 200;
            _tbSnapName.Margin = new Thickness(0, 0, 8, 6);
            snapRow.Children.Add(_tbSnapName);
            snapRow.Children.Add(UiHelpers.ActionButton("📸 创建离线 QCOW2 快照", OnCreateSnapshot));
            _cbSnaps = UiHelpers.StyledCombo("（暂无快照或虚拟机运行中）");
            _cbSnaps.MinWidth = 220;
            _cbSnaps.Margin = new Thickness(12, 0, 8, 6);
            snapRow.Children.Add(_cbSnaps);
            snapRow.Children.Add(UiHelpers.ActionButton("⏪ 回退至所选快照（离线）", OnApplySnapshot, danger: true));
            poolSp.Children.Add(snapRow);

            poolSp.Children.Add(UiHelpers.MutedText(
                "• Core 版本回退：在「版本管理」切换回 v0.7.9.1 / v0.7.9.1-hotfix.2，客体日用磁盘数据与已装软件保持原样。\n" +
                "• 客体磁盘数据回退：通过上方离线 QCOW2 快照或冷备份恢复，仅回滚 macOS 系统盘内部状态，不影响 Core 可执行文件。\n" +
                "• 安全铁律：绝不修改只读冻结基线磁盘；所有迁移/快照/恢复均要求 QEMU 完全关闭；运行时通过独占写锁 <disk>.svmetal.lock 阻止并发写入。", 11.8));
            root.Children.Add(UiHelpers.Card(poolSp));

            Content = UiHelpers.ScrollPage(root);
            RefreshDisk();
        }

        public void RefreshDisk()
        {
            var info = _app.DiskManager.InspectDisk(_app.ActiveAdapter);
            _txtDiskInfo.Text =
                $"当前 Core  : {_app.ActiveAdapter.Runtime.Manifest.Id}  (支持统一解耦磁盘={_app.ActiveAdapter.Runtime.Manifest.Capabilities.DecoupledDisk} | 只读基线={_app.ActiveAdapter.Runtime.Manifest.IsReadOnlyBaseline})\n" +
                $"磁盘来源   : {info.DiskSourceLabel}\n" +
                $"关联路径   : {info.DiskPath}\n" +
                $"磁盘状态   : {(info.Exists ? $"已就绪（实际占用 {info.ActualGiB:F2} GiB / 虚拟容量 {(info.VirtualGiB > 0 ? info.VirtualGiB + " GiB" : "未读 info")}）" : "尚未就绪（可离线零复制迁移现有日用盘，无需重复复制 57 GiB）")}\n" +
                $"独占写锁   : {(info.HasActiveWriteLock ? $"锁定中 ({info.WriteLockInfo})" : "未锁定（空闲）")}\n" +
                $"宿主剩余   : {info.HostFreeGiB:F2} GiB\n" +
                $"完整性检查 : {info.CheckSummary}\n" +
                $"只读基线源 : {info.BaselineDiskPath}  (存在={info.BaselineExists})";

            var sb = new StringBuilder();
            if (info.PoolDisks.Count == 0)
            {
                sb.AppendLine("（未发现 disks\\disks.json 磁盘池清单）");
            }
            else
            {
                foreach (var d in info.PoolDisks)
                {
                    sb.AppendLine($"• [{d.Id}] {d.Label} ({(d.ReadOnly ? "只读保护" : "可写日用")})");
                    sb.AppendLine($"    路径: {d.Path}");
                    sb.AppendLine($"    存在: {d.Exists} {(d.Exists ? $"({d.ActualGiB:F2} GiB)" : "")} | 写锁: {(d.HasLockFile ? d.LockInfo : "无")} | 兼容 Core: {string.Join(", ", d.CompatibleCores)}");
                }
            }
            _txtPoolInfo.Text = sb.ToString().TrimEnd();

            _cbSnaps.Items.Clear();
            if (info.Snapshots != null && info.Snapshots.Count > 0)
            {
                foreach (var s in info.Snapshots) _cbSnaps.Items.Add(s);
                _cbSnaps.SelectedIndex = 0;
            }
            else
            {
                _cbSnaps.Items.Add("（暂无离线快照或虚拟机运行中）");
                _cbSnaps.SelectedIndex = 0;
            }
        }

        private async void OnMigrateDailyDisk()
        {
            if (Services.DiskManagerService.IsAnyQemuRunning())
            {
                _showBanner("检测到 QEMU 正在运行！请先在 macOS 中正常关机后再执行日用磁盘迁移（绝不热移动运行中的磁盘）。");
                return;
            }
            string root = _app.Config.SvmetalRoot;
            string[] candidates =
            {
                Path.Combine(root, @"development\v0791\work\sv076\ti\instance\Tahoe-5060Ti.qcow2"),
                Path.Combine(root, @"development\v0791-hotfix.2\work\sv076\ti\instance\Tahoe-5060Ti.qcow2")
            };
            string src = null;
            foreach (var c in candidates) { if (File.Exists(c)) { src = c; break; } }
            if (src == null)
            {
                var dlg = new OpenFileDialog { Filter = "QCOW2 日用磁盘 (*.qcow2)|*.qcow2", Title = "选择要迁移至统一磁盘池的现有日用磁盘（严禁选择基线）" };
                if (dlg.ShowDialog() != true) return;
                src = dlg.FileName;
            }
            var ans = MessageBox.Show(
                $"即将把现有日用 macOS 磁盘零复制原子迁移至统一磁盘池：\n\n源路径：{src}\n目标路径：{_app.DiskManager.UnifiedDailyDiskPath}\n\n• 完整保留您已安装的软件、剪贴板 hotfix.1 与登录状态\n• 同盘瞬间移动，不额外占用 57 GiB 空间\n• 同时自动创建一个离线升级前 QCOW2 快照以便随时回退\n• 冻结基线不受任何影响\n\n确认执行迁移？",
                "统一日用磁盘零复制迁移确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;

            _showBanner("正在执行离线零复制原子迁移与 qemu-img 完整性校验...");
            var r = await _app.DiskManager.MigrateExistingDailyDiskAsync(src, createPreUpgradeSnapshot: true);
            _app.RefreshAdapters();
            _showBanner(r.message);
            RefreshDisk();
        }

        private async void OnCreateSnapshot()
        {
            string name = (_tbSnapName.Text ?? "").Trim();
            var r = await _app.DiskManager.CreateQcow2SnapshotAsync(_app.ActiveAdapter, name);
            _showBanner(r.message);
            RefreshDisk();
        }

        private async void OnApplySnapshot()
        {
            string line = _cbSnaps.SelectedItem as string ?? "";
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("（"))
            {
                _showBanner("当前无可恢复的离线快照。");
                return;
            }
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string tag = parts.Length >= 2 ? parts[1] : parts[0];
            var ans = MessageBox.Show(
                $"确认将当前日用磁盘回退至离线快照「{tag}」？\n（仅回退客体磁盘内部数据，不影响 Core 版本文件；冻结基线不受影响。）",
                "恢复离线快照确认", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;
            var r = await _app.DiskManager.ApplyQcow2SnapshotAsync(_app.ActiveAdapter, tag);
            _showBanner(r.message);
            RefreshDisk();
        }

        private async void OnPrepareDisk()
        {
            var ans = MessageBox.Show(
                "将从只读冻结基线冷复制约 57 GiB 的全新独立虚拟磁盘到当前目录，并执行全量 SHA-256 与 qemu-img 只读检查。\n确认开始？",
                "准备全新独立虚拟磁盘", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;

            _cts = new CancellationTokenSource();
            var prog = new Progress<(double pct, string stage)>(p => { _pb.Value = p.pct; _lblProgress.Text = p.stage; });
            var res = await _app.DiskManager.PrepareIndependentDiskAsync(_app.ActiveAdapter, prog, _cts.Token);
            _app.RefreshAdapters();
            _showBanner(res.message);
            RefreshDisk();
        }

        private async void OnCheckDisk()
        {
            _showBanner("正在执行离线只读 qemu-img check...");
            var res = await _app.DiskManager.RunQemuImgCheckAsync(_app.ActiveAdapter);
            _showBanner(res.message);
            RefreshDisk();
        }

        private async void OnBackup()
        {
            var dlg = new SaveFileDialog { FileName = $"Tahoe-Daily-backup-{DateTime.Now:yyyyMMdd}.qcow2", Filter = "QCOW2 镜像 (*.qcow2)|*.qcow2" };
            if (dlg.ShowDialog() != true) return;
            _cts = new CancellationTokenSource();
            var prog = new Progress<(double pct, string stage)>(p => { _pb.Value = p.pct; _lblProgress.Text = p.stage; });
            var res = await _app.DiskManager.ColdBackupDiskAsync(_app.ActiveAdapter, dlg.FileName, prog, _cts.Token);
            _showBanner(res.message);
        }

        private async void OnRestore()
        {
            var dlg = new OpenFileDialog { Filter = "QCOW2 备份 (*.qcow2)|*.qcow2", Title = "选择要恢复的冷备份磁盘" };
            if (dlg.ShowDialog() != true) return;
            var ans = MessageBox.Show(
                $"高危覆盖确认：\n即将使用 {dlg.FileName} 覆盖当前关联的可写虚拟磁盘。\n冻结基线不受影响。\n\n确认执行恢复？",
                "恢复磁盘二次确认", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ans != MessageBoxResult.Yes) return;

            _cts = new CancellationTokenSource();
            var prog = new Progress<(double pct, string stage)>(p => { _pb.Value = p.pct; _lblProgress.Text = p.stage; });
            var res = await _app.DiskManager.RestoreDiskFromBackupAsync(_app.ActiveAdapter, dlg.FileName, prog, _cts.Token);
            _showBanner(res.message);
            RefreshDisk();
        }

        private void OnOpenDir()
        {
            string d = Path.GetDirectoryName(_app.ActiveAdapter.Runtime.DiskPath);
            if (!Directory.Exists(d)) d = _app.DiskManager.DiskPoolDir;
            if (Directory.Exists(d)) Process.Start("explorer.exe", d);
        }
    }
}
