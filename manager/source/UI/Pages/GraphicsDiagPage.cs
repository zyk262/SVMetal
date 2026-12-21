using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.UI.Pages
{
    public class GraphicsDiagPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBlock _txtSummary;
        private readonly SparklineChart _chUniqueFps;
        private readonly SparklineChart _chFrameMs;

        public GraphicsDiagPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("图形诊断与高刷性能监控",
                "目标 NVIDIA GPU Vulkan/Metal2Vulkan 隔离状态、真实生效分辨率/刷新率与防造假 120Hz 帧时间遥测"));

            var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            btns.Children.Add(UiHelpers.ActionButton("🔍 运行 Vulkan 枚举自检 (Enum)", () => RunDiag("Enum"), primary: true));
            btns.Children.Add(UiHelpers.ActionButton("✅ 运行完整配置检查 (Check)", () => RunDiag("Check")));
            btns.Children.Add(UiHelpers.ActionButton("🧪 运行无盘 OVMF 图形验证 (Firmware)", () => RunDiag("Firmware")));
            btns.Children.Add(UiHelpers.ActionButton("↩ 一键回退至 720p 60Hz 安全模式", OnQuickRollback720p, danger: true));
            root.Children.Add(btns);

            // Live FPS & Frame-Time Sparklines
            var chGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -10, 2) };
            _chUniqueFps = new SparklineChart("真实新帧呈现速率 (Host Unique FPS)", " FPS", "#34D399", 125) { Margin = new Thickness(0, 0, 10, 10) };
            _chFrameMs   = new SparklineChart("P95 帧时间走势 (120Hz 目标 8.33ms)", " ms", "#FBBF24", 35) { Margin = new Thickness(0, 0, 10, 10) };
            chGrid.Children.Add(_chUniqueFps);
            chGrid.Children.Add(_chFrameMs);
            root.Children.Add(chGrid);

            var sp = new StackPanel();
            sp.Children.Add(UiHelpers.SectionTitle("图形管线真实生效状态与防造假 SV080 性能明细"));
            _txtSummary = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12.2,
                TextWrapping = TextWrapping.Wrap
            };
            _txtSummary.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            sp.Children.Add(_txtSummary);
            root.Children.Add(UiHelpers.Card(sp));

            var note = new StackPanel();
            note.Children.Add(UiHelpers.SectionTitle("防造假帧率口径与 TB4 物理瓶颈声明"));
            note.Children.Add(UiHelpers.MutedText(
                "• 客体声明刷新率：Reims 通过 RGFX GET_DISPLAYS 向 macOS 声明的目标刷新率（60 Hz 或 120 Hz）。\n" +
                "• 客体新帧生成速度 (guest_new_fps)：macOS WindowServer / Metal 实际提交的新 PRESENT_SURFACE 频率。\n" +
                "• 宿主去重真实新帧率 (host_unique_fps) 与重复帧比例 (dup_pct)：严格扣除了同一帧的重复呈现与插帧，绝不将 60 FPS 重复呈现虚报为原生 120 FPS。\n" +
                "• 物理带宽与跨卡合成说明：当独立显卡或 eGPU 与显示器直连 GPU 不同时，实际帧率受 PCIe/Thunderbolt 回传带宽与 DWM 跨卡合成耗时影响（详见 acq_ms / pres_ms 实测值）。", 12));
            root.Children.Add(UiHelpers.Card(note));

            Content = UiHelpers.ScrollPage(root);
        }

        private async void RunDiag(string mode)
        {
            _showBanner($"正在执行目标 GPU {mode} 图形诊断...");
            var r = await _app.Lifecycle.LaunchAsync(_app.ActiveAdapter, mode, false);
            _showBanner(r.message);
        }

        private void OnQuickRollback720p()
        {
            if (DiskManagerService.IsAnyQemuRunning())
            {
                _showBanner("虚拟机正在运行，请先正常关机后再一键回退至 720p 60Hz（管理器不会擅自重启虚拟机）。");
                return;
            }
            try
            {
                _app.ActiveAdapter.ResetToSafe720p();
                _showBanner("已一键回退至 1280×720 @ 60Hz 安全模式。");
            }
            catch (Exception ex) { _showBanner($"回退失败：{ex.Message}"); }
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            var hist = _app.Telemetry.GetHistory();
            _chUniqueFps.SetData(hist.Select(x => x.HostUniqueFps ?? x.HostPresentHz ?? 0.0).ToList());
            _chFrameMs.SetData(hist.Select(x => x.FrameTimeP95Ms ?? x.HostFrameTimeMs ?? 0.0).ToList());

            var prof = _app.ActiveAdapter?.ReadProfile();
            string targetCfg = prof != null ? $"{prof.GuestMode} @{prof.RefreshHz}Hz ({prof.WindowMode}, Scale={prof.GuestScale})" : "N/A";
            string macReport = s.Guest != null && s.Guest.Connected
                ? $"{s.Guest.DisplayRes} @ {s.Guest.DisplayHz}"
                : "N/A（统一客体代理未连接）";

            _txtSummary.Text =
                $"锁定硬件   : {s.GpuName}  |  UUID={s.GpuUuid}  (匹配={s.GpuUuidMatches})\n" +
                $"PCIe / 状态: {s.GpuPcieLink}  |  GPU 占用 {s.GpuUtilPercent:F0}%  |  显存 {s.GpuVramUsedMiB:F0}/{s.GpuVramTotalMiB:F0} MiB  |  温度 {s.GpuTempC:F1}°C  |  功耗 {s.GpuPowerW:F2} W\n" +
                $"PCIe Replay: {s.PcieReplayCount?.ToString() ?? "无新采样"}  |  最近运行: {s.ActiveRunName}\n" +
                $"----------------------------------------------------------------------\n" +
                $"目标配置 (profile.json) : {targetCfg}\n" +
                $"RGFX 实际生效模式       : {s.GuestResolution} @ {(s.DeclaredRefreshHz.HasValue ? s.DeclaredRefreshHz.Value + " Hz" : "N/A")}\n" +
                $"macOS 客体实报显示模式  : {macReport}\n" +
                $"Host Swapchain 分辨率   : {s.HostSwapchainResolution}  (重建次数: {s.SwapchainRebuildCount}  |  PresentMode: {s.VulkanPresentMode})\n" +
                $"----------------------------------------------------------------------\n" +
                $"客体新帧生成速度        : {(s.GuestNewFps.HasValue ? $"{s.GuestNewFps:F1} FPS" : "N/A（需 Core v0.8.0 运行流）")}\n" +
                $"宿主实际呈现帧率        : {(s.HostPresentHz.HasValue ? $"{s.HostPresentHz:F1} FPS" : "N/A")}\n" +
                $"宿主真实去重新帧率      : {(s.HostUniqueFps.HasValue ? $"{s.HostUniqueFps:F1} FPS" : "N/A")}  |  重复帧比例: {(s.DuplicateFramePct.HasValue ? $"{s.DuplicateFramePct:F1}%" : "N/A")}\n" +
                $"帧时间 (Avg / P95 / P99): {(s.FrameTimeAvgMs.HasValue ? $"{s.FrameTimeAvgMs:F2} / {s.FrameTimeP95Ms:F2} / {s.FrameTimeP99Ms:F2} ms" : "N/A")}\n" +
                $"Vulkan Acquire / Present: {(s.PresentAcquireMs.HasValue ? $"{s.PresentAcquireMs:F2} / {s.PresentSubmitMs:F2} ms" : "N/A")}  |  超周期帧(含按需/视频)={s.DroppedFrames?.ToString() ?? "N/A"}  宿主合并={s.CoalescedFrames?.ToString() ?? "N/A"}\n" +
                $"Vulkan 错误计数         : {s.VulkanErrorCount}  |  Device Lost 计数: {s.DeviceLostCount}";
        }
    }
}
