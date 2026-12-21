using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SVMetalManager.Models;

namespace SVMetalManager.UI.Pages
{
    public class AudioDiagPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly TextBlock _txtStatus;
        private readonly TextBlock _txtHostSession;
        private readonly ProgressBar _peakBar;
        private readonly TextBlock _txtBtWarning;
        private readonly TextBox _tbProbeOut;

        public AudioDiagPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("音频诊断",
                "Windows CoreAudio 实时会话/电平监控、QEMU DirectSound 缓冲与欠载追踪、及 macOS Tahoe/Logic Pro 架构说明"));

            var btns = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            btns.Children.Add(UiHelpers.ActionButton("🔊 实时探测 CoreAudio & WinMM", () => RunAudioProbe("--list"), primary: true));
            btns.Children.Add(UiHelpers.ActionButton("🎧 仅检查当前 QEMU 音频会话", () => RunAudioProbe("--inspect-live")));
            btns.Children.Add(UiHelpers.ActionButton("🎹 枚举 Windows WinMM MIDI 设备", RunMidiProbe));
            root.Children.Add(btns);

            // Live Windows CoreAudio Session Card
            var liveSp = new StackPanel();
            liveSp.Children.Add(UiHelpers.SectionTitle("Windows 宿主 CoreAudio 实时链路（纯只读 COM 采集）"));
            _txtHostSession = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12.2, TextWrapping = TextWrapping.Wrap };
            _txtHostSession.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            liveSp.Children.Add(_txtHostSession);

            var meterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            meterRow.Children.Add(UiHelpers.MutedText("QEMU 实时输出峰值电平：", 12));
            _peakBar = new ProgressBar { Width = 280, Height = 14, Minimum = 0, Maximum = 100, Value = 0, Margin = new Thickness(8, 2, 0, 0) };
            meterRow.Children.Add(_peakBar);
            liveSp.Children.Add(meterRow);

            _txtBtWarning = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            _txtBtWarning.SetResourceReference(TextBlock.ForegroundProperty, "WarnBrush");
            liveSp.Children.Add(_txtBtWarning);
            root.Children.Add(UiHelpers.Card(liveSp));

            // QEMU Audio Config & Trace Card
            var sp = new StackPanel();
            sp.Children.Add(UiHelpers.SectionTitle("QEMU 虚拟音频配置与真实内部追踪（不可获取项明确标 N/A）"));
            _txtStatus = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12.2, TextWrapping = TextWrapping.Wrap };
            _txtStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            sp.Children.Add(_txtStatus);
            root.Children.Add(UiHelpers.Card(sp));

            var outCard = new StackPanel();
            outCard.Children.Add(UiHelpers.SectionTitle("宿主探测输出"));
            _tbProbeOut = UiHelpers.StyledTextBox("点击上方按钮读取实时 Windows CoreAudio / WinMM / MIDI 诊断输出（纯只读，绝不修改任何系统音频配置）。", readOnly: true);
            _tbProbeOut.AcceptsReturn = true;
            _tbProbeOut.Height = 190;
            _tbProbeOut.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _tbProbeOut.FontFamily = new System.Windows.Media.FontFamily("Consolas");
            outCard.Children.Add(_tbProbeOut);
            root.Children.Add(UiHelpers.Card(outCard));

            var note = new StackPanel();
            note.Children.Add(UiHelpers.SectionTitle("v0.7.9.1-hotfix.2 架构说明与 Logic Pro 诚实边界"));
            note.Children.Add(UiHelpers.MutedText(
                "• Reims-QEMU DirectSound 在写指针前硬编码 60 ms 安全预留（DSOUND_RESERVE_US），且 DirectSound 写指针超前约 20–30 ms、macOS AppleVirtIOSound 单周期约 85.33 ms；因此 hotfix.2 强制输出环形缓冲 >= 185.76 ms（stable 240 ms），彻底消除 <=90 ms 时 free=0 的静默死锁。\n" +
                "• macOS Tahoe x86-64 不再内置 AppleHDA 驱动（ich9-intel-hda 仅支持 OpenCore 启动音效）；桌面音频请使用 virtio-sound（首选）或 usb-audio（仅输出备用）。\n" +
                "• 使用蓝牙耳机（如 HUAWEI FreeClip 2）时建议保持「音频输入（麦克风）」关闭（audioin 路由至 none），避免 Windows 触发 16 kHz 单声道 HFP 通话模式。\n" +
                "• DirectSound 稳态缓冲约 72 ms，适合日常桌面、视频播放与非实时监听编曲；Logic Pro <10 ms 专业低延迟监听建议在 v0.8.0 采用物理 USB 声卡白名单透传或原生 WASAPI 后端。", 12));
            root.Children.Add(UiHelpers.Card(note));

            Content = UiHelpers.ScrollPage(root);
        }

        private async void RunAudioProbe(string arg)
        {
            string script = Path.Combine(_app.ActiveAdapter.Runtime.RootPath, @"audio\svaudio_host.py");
            await RunPyTool(script, arg, "宿主音频设备探测");
        }

        private async void RunMidiProbe()
        {
            string script = Path.Combine(_app.ActiveAdapter.Runtime.RootPath, @"midi\svmidi_host.py");
            await RunPyTool(script, "--list", "宿主 MIDI 设备枚举");
        }

        private async Task RunPyTool(string script, string arg, string label)
        {
            if (!File.Exists(script))
            {
                _tbProbeOut.Text = $"当前所选 Core 版本 ({_app.ActiveAdapter.Runtime.Manifest.Id}) 未包含脚本：{script}";
                return;
            }
            string py = Environment.GetEnvironmentVariable("SVMETAL_PYTHON");
            if (string.IsNullOrWhiteSpace(py) || !File.Exists(py)) py = "python.exe";
            _showBanner($"正在执行 {label}...");
            string output = await Task.Run(() =>
            {
                var psi = new ProcessStartInfo(py, $"-X utf8 \"{script}\" {arg}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    string e = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    return string.IsNullOrWhiteSpace(e) ? o : o + "\n" + e;
                }
            });
            _tbProbeOut.Text = output.Trim();
            _showBanner($"{label}完成。");
        }

        public void UpdateTelemetry(TelemetrySnapshot s)
        {
            var prof = _app.ActiveAdapter.ReadProfile();
            string dsoBufStr = s.AudioDsoBufferBytes.HasValue
                ? $"{s.AudioDsoBufferBytes.Value} B" + (s.AudioDsoBufferBytes.Value < 18000 ? " [⚠ 过小，存在 free=0 静默死锁风险！]" : " [正常]")
                : "N/A";
            string trimStr = s.AudioDsoMarginUs.HasValue
                ? $"余量 {s.AudioDsoMarginUs.Value / 1000.0:F1} ms | 时钟漂移 {(s.AudioDsoDriftMhz ?? 0)} mHz"
                : "N/A";

            _txtHostSession.Text =
                $"宿主默认输出端点 : {s.AudioEndpointName}\n" +
                $"端点混音格式/音量: {s.AudioEndpointMixFormat}  |  音量 {s.AudioEndpointVolumePct:F0}%  |  静音={(s.AudioEndpointMuted ? "是" : "否")}\n" +
                $"QEMU 播放会话    : {s.AudioSessionState}" +
                (s.AudioSessionFound ? $"  |  应用音量 {s.AudioSessionVolumePct:F0}%  |  静音={(s.AudioSessionMuted ? "是" : "否")}  |  实时峰值 {s.AudioSessionPeak:F4}" : "");

            _peakBar.Value = Math.Max(0, Math.Min(100, s.AudioSessionPeak * 100.0));

            if (s.AudioCaptureBtHfpRisk)
            {
                _txtBtWarning.Text = $"⚠ 检测到 QEMU 正占用蓝牙麦克风「{s.AudioCaptureEndpointName}」(16 kHz 单声道 HFP)，可能影响立体声播放！建议关机后将 Core 切换至 v0.7.9.1-hotfix.2 并保持「音频输入」关闭。";
                _txtBtWarning.Visibility = Visibility.Visible;
            }
            else
            {
                _txtBtWarning.Visibility = Visibility.Collapsed;
            }

            _txtStatus.Text =
                $"音频开关与设备   : {(prof.Audio ? "已启用" : "已关闭")}  |  设备={prof.AudioDevice}  |  后端={prof.AudioBackend}  |  档位={prof.AudioProfile}\n" +
                $"采样率 / 输入    : {prof.AudioSampleRate} Hz  |  麦克风输入={(prof.AudioInput ? "开启" : "关闭(保护蓝牙A2DP)")}  |  轻量追踪={(prof.AudioDiagTrace ? "开启" : "关闭")}\n" +
                $"QEMU 实测波形格式: {s.AudioDsoWaveFormat}  |  DirectSound 环形缓冲={dsoBufStr}\n" +
                $"客体 PCM 协商    : {s.AudioGuestPcmParams}  |  最近状态={s.AudioGuestPcmState}\n" +
                $"欠载 / 间隙计数  : {s.AudioUnderrunStatus}\n" +
                $"DirectSound 同步 : {trimStr}\n" +
                $"音频运行错误     : {s.AudioErrorCount} 次  |  最近={s.AudioLastError}\n" +
                $"RTP-MIDI / USB   : MIDI={(prof.Midi ? $"UDP {prof.MidiPort} (运行={s.MidiAlive})" : "关闭")}  |  USB透传={(prof.UsbPassthrough ? $"白名单 {prof.UsbWhitelist.Count} 项" : "关闭")}";
        }
    }
}
