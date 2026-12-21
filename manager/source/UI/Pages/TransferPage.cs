using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SVMetalManager.Models;

namespace SVMetalManager.UI.Pages
{
    public class TransferPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBlock _lblServiceStatus;
        private readonly StackPanel _queuePanel;
        private List<TransferTaskModel> _lastTasks = new List<TransferTaskModel>();

        public TransferPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("文件传输",
                "集成 SVTransfer v0.7.9.1（支持拖入此区域、文件/文件夹选择、流式 SHA-256 进度、取消/重试及打开 WebDAV 共享目录）"));

            // Drop Zone Card
            var dropContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 10) };
            dropContent.Children.Add(UiHelpers.PrimaryText("📥 将 Windows 文件或文件夹拖拽至此处发送至 macOS", 14.5, FontWeights.SemiBold));
            dropContent.Children.Add(UiHelpers.MutedText("支持多文件、.logicx 工程包、1GB+ 音源与中文/Emoji 文件名；保留原有虚拟机窗口拖拽入口", 12));
            _lblServiceStatus = UiHelpers.MutedText("SVTransfer 状态：检测中...", 11.5);
            _lblServiceStatus.Margin = new Thickness(0, 6, 0, 10);
            dropContent.Children.Add(_lblServiceStatus);

            var btnRow = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
            btnRow.Children.Add(UiHelpers.ActionButton("📄 选择文件发送", OnPickFiles, primary: true));
            btnRow.Children.Add(UiHelpers.ActionButton("📁 选择文件夹发送", OnPickFolder));
            btnRow.Children.Add(UiHelpers.ActionButton("▶ 启动本地测试服务", OnToggleStandalone));
            btnRow.Children.Add(UiHelpers.ActionButton("📂 打开 Windows 共享文件夹 (shared)", OnOpenShared));
            dropContent.Children.Add(btnRow);

            var dropBox = UiHelpers.Card(dropContent);
            dropBox.AllowDrop = true;
            dropBox.DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            dropBox.Drop += async (s, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (paths != null && paths.Length > 0)
                    {
                        var res = await _app.Transfer.SendPathsAsync(_app.ActiveAdapter, paths);
                        _showBanner(res.message);
                        await RefreshTasksAsync();
                    }
                }
            };
            root.Children.Add(dropBox);

            // Queue & History Card
            var qWrap = new StackPanel();
            var qHead = new DockPanel();
            var qt = UiHelpers.SectionTitle("传输队列与历史记录");
            DockPanel.SetDock(qt, Dock.Left);
            var refBtn = UiHelpers.ActionButton("🔄 刷新队列", async () => await RefreshTasksAsync());
            DockPanel.SetDock(refBtn, Dock.Right);
            qHead.Children.Add(qt);
            qHead.Children.Add(refBtn);
            qWrap.Children.Add(qHead);

            _queuePanel = new StackPanel();
            _queuePanel.Children.Add(UiHelpers.MutedText("暂无传输任务。", 12));
            qWrap.Children.Add(_queuePanel);
            root.Children.Add(UiHelpers.Card(qWrap));

            Content = UiHelpers.ScrollPage(root);
        }

        private async void OnPickFiles()
        {
            var dlg = new OpenFileDialog { Multiselect = true, Title = "选择要发送到 macOS 的文件" };
            if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
            {
                var res = await _app.Transfer.SendPathsAsync(_app.ActiveAdapter, dlg.FileNames);
                _showBanner(res.message);
                await RefreshTasksAsync();
            }
        }

        private async void OnPickFolder()
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "选择要发送到 macOS 的文件夹或 .logicx 工程包" })
            {
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                {
                    var res = await _app.Transfer.SendPathsAsync(_app.ActiveAdapter, new[] { dlg.SelectedPath });
                    _showBanner(res.message);
                    await RefreshTasksAsync();
                }
            }
        }

        private async void OnToggleStandalone()
        {
            if (_app.Transfer.IsStandaloneRunning)
            {
                _app.Transfer.StopStandaloneService();
                _showBanner("已停止管理器托管的本地 SVTransfer 服务。");
            }
            else
            {
                var res = _app.Transfer.StartStandaloneService(_app.ActiveAdapter);
                _showBanner(res.message);
            }
            await RefreshTasksAsync();
        }

        private void OnOpenShared()
        {
            string dir = _app.ActiveAdapter.Runtime.SharedDirPath;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", dir);
        }

        public async System.Threading.Tasks.Task RefreshTasksAsync()
        {
            var prof = _app.ActiveAdapter.ReadProfile();
            var (alive, tasks) = await _app.Transfer.PollTasksAsync(prof.DropPort);
            _lastTasks = tasks;
            _lblServiceStatus.Text = alive
                ? $"SVTransfer 在线 (127.0.0.1:{prof.DropPort}) | 目标目录：{prof.DropTarget} | 模式：{(_app.Transfer.IsStandaloneRunning ? "管理器本地服务" : "虚拟机会话托管")}"
                : $"SVTransfer 离线 (端口 {prof.DropPort}) | 可启动虚拟机或点击「启动本地测试服务」体验传输队列";

            _queuePanel.Children.Clear();
            if (tasks.Count == 0)
            {
                _queuePanel.Children.Add(UiHelpers.MutedText("暂无传输任务。", 12));
                return;
            }

            foreach (var t in tasks)
            {
                var cardSp = new StackPanel();
                string names = string.Join(", ", t.RootNames.Take(3)) + (t.RootNames.Count > 3 ? $" 等 {t.RootNames.Count} 项" : "");
                string shaNote = t.State == "completed" ? "SHA-256 校验通过" : t.State == "scanning" ? "正在流式计算 SHA-256" : t.State == "failed" ? $"失败: {t.ErrorCode}" : t.State;
                cardSp.Children.Add(UiHelpers.PrimaryText($"[{t.TaskId}] {names}  —  {shaNote}", 13, FontWeights.SemiBold));
                cardSp.Children.Add(UiHelpers.MutedText(
                    $"文件：{t.FilesCompleted}/{t.TotalFiles} | 大小：{FmtBytes(t.BytesTransferred)} / {FmtBytes(t.TotalBytes)} | " +
                    $"进度：{t.Percent:F1}% | 速度：{t.SpeedBps / 1048576.0:F1} MB/s | 剩余：{(t.EtaSeconds.HasValue ? $"{t.EtaSeconds:F0}s" : "--")}", 11.8));
                var pb = new ProgressBar { Value = t.Percent, Maximum = 100, Height = 6, Margin = new Thickness(0, 6, 0, 6) };
                cardSp.Children.Add(pb);

                if (t.SavedPaths.Count > 0)
                    cardSp.Children.Add(UiHelpers.MutedText("客体保存位置：" + string.Join("; ", t.SavedPaths.Take(2)), 11.5));
                if (!string.IsNullOrEmpty(t.ErrorMessage))
                    cardSp.Children.Add(UiHelpers.MutedText("原因：" + t.ErrorMessage, 11.5));

                var rowBtns = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
                string tid = t.TaskId;
                if (t.State == "scanning" || t.State == "queued" || t.State == "transferring")
                {
                    rowBtns.Children.Add(UiHelpers.ActionButton("取消", async () => { await _app.Transfer.CancelTaskAsync(prof.DropPort, tid); await RefreshTasksAsync(); }, danger: true));
                }
                if (t.State == "failed" || t.State == "cancelled")
                {
                    rowBtns.Children.Add(UiHelpers.ActionButton("重试", async () => { await _app.Transfer.RetryTaskAsync(prof.DropPort, tid); await RefreshTasksAsync(); }));
                }
                if (rowBtns.Children.Count > 0) cardSp.Children.Add(rowBtns);

                var sub = UiHelpers.Card(cardSp, new Thickness(0, 6, 0, 6), new Thickness(12, 10, 12, 10));
                sub.SetResourceReference(Border.BackgroundProperty, "BgCardAlt");
                _queuePanel.Children.Add(sub);
            }
        }

        private static string FmtBytes(long b)
        {
            if (b >= 1073741824L) return $"{b / 1073741824.0:F2} GB";
            if (b >= 1048576L) return $"{b / 1048576.0:F1} MB";
            if (b >= 1024L) return $"{b / 1024.0:F1} KB";
            return $"{b} B";
        }
    }
}
