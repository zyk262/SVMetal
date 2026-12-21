using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SVMetalManager.Models;

namespace SVMetalManager.UI
{
    public class TrayService : IDisposable
    {
        private readonly NotifyIcon _icon;

        public TrayService(string iconPath, Action onOpen, Action onQuickStart, Action onSafeMode, Action onShutdown, Action onExitManager)
        {
            _icon = new NotifyIcon
            {
                Text = "SVMetal Manager v0.1.0 — 初始化中",
                Visible = true
            };
            try
            {
                if (File.Exists(iconPath)) _icon.Icon = new Icon(iconPath);
                else _icon.Icon = SystemIcons.Application;
            }
            catch { _icon.Icon = SystemIcons.Application; }

            var menu = new ContextMenuStrip();
            menu.Items.Add("打开 SVMetal Manager", null, (_, __) => onOpen?.Invoke());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("快速启动（含安全检查）", null, (_, __) => onQuickStart?.Invoke());
            menu.Items.Add("安全模式启动 (720p)", null, (_, __) => onSafeMode?.Invoke());
            menu.Items.Add("正常关机 (ACPI/QMP)", null, (_, __) => onShutdown?.Invoke());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出管理器（不影响运行中的虚拟机）", null, (_, __) => onExitManager?.Invoke());

            _icon.ContextMenuStrip = menu;
            _icon.DoubleClick += (_, __) => onOpen?.Invoke();
        }

        public void UpdateState(VmState state, string coreId)
        {
            try
            {
                string tip = $"SVMetal Manager [{coreId}] — {state.ToDisplayName()}";
                if (tip.Length > 63) tip = tip.Substring(0, 63);
                _icon.Text = tip;
            }
            catch { }
        }

        public void ShowBalloon(string title, string text)
        {
            try { _icon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); } catch { }
        }

        public void Dispose()
        {
            if (_icon != null)
            {
                _icon.Visible = false;
                _icon.Dispose();
            }
        }
    }
}
