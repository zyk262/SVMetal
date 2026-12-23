using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.UI.Pages
{
    public class AudioDiagPage : UserControl
    {
        private readonly AppController _app;
        private readonly Action<string> _showBanner;
        private readonly CheckBox _ckMicInput;
        private readonly TextBlock _lblMicStatus;
        private readonly TextBlock _lblMicDetail;
        private readonly TextBlock _txtStatus;
        private readonly TextBlock _txtHostSession;
        private readonly ProgressBar _peakBar;
        private readonly ProgressBar _micPeakBar;
        private readonly TextBlock _txtBtWarning;
        private readonly TextBox _tbProbeOut;
        private bool _updatingMicToggle;

        public AudioDiagPage(AppController app, Action<string> showBanner)
        {
            _app = app;
            _showBanner = showBanner;

            var root = new StackPanel();
            root.Children.Add(UiHelpers.PageHeader("音频诊断",
                "麦克风输入开关、Windows CoreAudio 默认播放/录音端点监控与 QEMU DirectSound (Studio / f32 / MMCSS) 追踪"));

            // Microphone Input Card
            var micCard = new StackPanel();
            micCard.Children.Add(UiHelpers.SectionTitle("麦克风输入"));
            _ckMicInput = new CheckBox
            {
                Content = "启用麦克风输入（默认使用 Windows 默认录音设备，与音频输出同时工作）",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 2, 0, 8),
                VerticalAlignment = VerticalAlignment.Center
            };
            _ckMicInput.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimary");
            _ckMicInput.Checked += (_, __) => OnMicToggled(true);
            _ckMicInput.Unchecked += (_, __) => OnMicToggled(false);
            micCard.Children.Add(_ckMicInput);

            var micStRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            micStRow.Children.Add(UiHelpers.MutedText("输入状态：", 12.5));
            _lblMicStatus = UiHelpers.PrimaryText("检测中...", 12.5, FontWeights.SemiBold);
            micStRow.Children.Add(_lblMicStatus);
            micCard.Children.Add(micStRow);

            _lblMicDetail = UiHelpers.MutedText("", 12);
            micCard.Children.Add(_lblMicDetail);
            root.Children.Add(UiHelpers.Card(micCard));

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
            _peakBar = new ProgressBar { Width = 220, Height = 14, Minimum = 0, Maximum = 100, Value = 0, Margin = new Thickness(8, 2, 18, 0) };
            meterRow.Children.Add(_peakBar);
            meterRow.Children.Add(UiHelpers.MutedText("宿主默认麦克风电平：", 12));
            _micPeakBar = new ProgressBar { Width = 180, Height = 14, Minimum = 0, Maximum = 100, Value = 0, Margin = new Thickness(8, 2, 0, 0) };
            meterRow.Children.Add(_micPeakBar);
            liveSp.Children.Add(meterRow);

            _txtBtWarning = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            _txtBtWarning.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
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
            note.Children.Add(UiHelpers.SectionTitle("Core v0.8.4.1 音频稳定性说明与已知边界"));
            note.Children.Add(UiHelpers.MutedText(
                "• Studio 档位使用 400 ms DirectSound 环形缓冲 + 120 ms 安全预留 + 32-bit Float (f32，端点不支持时自动回退 s16) + MMCSS Pro Audio 调度 + 4 ms 恢复淡入 + 平滑时钟微调，并自动匹配宿主机默认音频设备采样率。\n" +
                "• 实测表明，随机爆音次数和幅度已较早期版本明显下降（gap=1 欠载从每小时约 79 次降至 0 次），但真实 macOS 下仍存在偶发轻微爆音，尚未达到完全零爆音或 Logic Pro 专业低延迟验收标准。\n" +
                "• 若 Windows 默认麦克风为蓝牙耳机，仅在 macOS 实际开启录音时可能切换至 16 kHz HFP 模式；希望播放全程保持高音质 A2DP 立体声时，可关闭麦克风输入或将 Windows 默认录音设备改选为独立麦克风。", 12));
            root.Children.Add(UiHelpers.Card(note));

            Content = UiHelpers.ScrollPage(root);
            SyncMicToggleFromCore();
        }

        private void SyncMicToggleFromCore()
        {
            if (_app.ActiveAdapter == null) return;
            var rt = _app.ActiveAdapter.Runtime;
            var prof = _app.ActiveAdapter.ReadProfile();
            _updatingMicToggle = true;
            try
            {
                bool canEdit = !rt.Manifest.IsReadOnlyBaseline && rt.Manifest.AllowEditConfig && rt.Manifest.Capabilities.AudioSwitch;
                _ckMicInput.IsEnabled = canEdit;
                _ckMicInput.IsChecked = prof.Audio && prof.AudioInput;
            }
            finally
            {
                _updatingMicToggle = false;
            }
        }

        private void OnMicToggled(bool enabled)
        {
            if (_updatingMicToggle) return;
            try
            {
                _app.ActiveAdapter.SetAudioInput(enabled);
                bool running = VmIdentityService.TryGetActiveSession(_app.ActiveAdapter.Runtime.TiWorkPath, out _);
                _showBanner(enabled
                    ? (running ? "已开启麦克风输入（当前虚拟机运行中，正常关机并重启虚拟机后生效）。" : "已开启麦克风输入（启动虚拟机后将接入 Windows 默认录音设备）。")
                    : (running ? "已关闭麦克风输入（当前虚拟机运行中，下次启动后生效）。" : "已关闭麦克风输入（audioin 将路由至静默后端）。"));
                SyncMicToggleFromCore();
            }
            catch (Exception ex)
            {
                _showBanner($"切换麦克风输入失败：{ex.Message}");
                SyncMicToggleFromCore();
            }
        }

        private string ResolveServiceScript(string primaryRel, string fallbackRel)
        {
            string p1 = Path.Combine(_app.ActiveAdapter.Runtime.RootPath, primaryRel);
            if (File.Exists(p1)) return p1;
            return Path.Combine(_app.ActiveAdapter.Runtime.RootPath, fallbackRel);
        }

        private async void RunAudioProbe(string arg)
        {
            string script = ResolveServiceScript(@"services\audio\svaudio_host.py", @"audio\svaudio_host.py");
            await RunPyTool(script, arg, "宿主音频设备探测");
        }

        private async void RunMidiProbe()
        {
            string script = ResolveServiceScript(@"services\midi\svmidi_host.py", @"midi\svmidi_host.py");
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
            SyncMicToggleFromCore();
            var prof = _app.ActiveAdapter.ReadProfile();

            if (!prof.Audio || !prof.AudioInput)
            {
                _lblMicStatus.Text = "已关闭（audioin 路由至静默 none）";
                _lblMicStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            }
            else if (!s.AudioMicPrivacyAllowed)
            {
                _lblMicStatus.Text = "⚠ Windows 麦克风隐私权限被禁止";
                _lblMicStatus.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            }
            else if (s.AudioDefaultCaptureMuted)
            {
                _lblMicStatus.Text = $"已开启 · ⚠ 宿主默认麦克风处于静音 ({s.AudioDefaultCaptureName})";
                _lblMicStatus.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            }
            else
            {
                _lblMicStatus.Text = s.AudioCaptureSessionFound
                    ? $"已开启 · QEMU 采集会话={s.AudioCaptureSessionState} ({s.AudioDefaultCaptureName})"
                    : $"已开启 · 默认录音设备={s.AudioDefaultCaptureName}";
                _lblMicStatus.SetResourceReference(TextBlock.ForegroundProperty, "Success");
            }
            _lblMicDetail.Text =
                $"Windows 默认录音设备：{s.AudioDefaultCaptureName} | 格式：{s.AudioDefaultCaptureMixFormat} | 音量：{s.AudioDefaultCaptureVolumePct:F0}% | 静音：{(s.AudioDefaultCaptureMuted ? "是" : "否")} | 系统麦克风权限：{(s.AudioMicPrivacyAllowed ? "允许" : "禁止")}";

            string dsoBufStr = s.AudioDsoBufferBytes.HasValue
                ? $"{s.AudioDsoBufferBytes.Value} B" + (s.AudioDsoBufferBytes.Value < 18000 ? " [⚠ 过小，存在 free=0 静默死锁风险！]" : " [正常]")
                : "N/A";
            string trimStr = s.AudioDsoMarginUs.HasValue
                ? $"余量 {s.AudioDsoMarginUs.Value / 1000.0:F1} ms | 时钟漂移 {(s.AudioDsoDriftMhz ?? 0)} mHz"
                : "N/A";

            _txtHostSession.Text =
                $"宿主默认输出端点 : {s.AudioEndpointName}\n" +
                $"输出混音格式/音量: {s.AudioEndpointMixFormat}  |  音量 {s.AudioEndpointVolumePct:F0}%  |  静音={(s.AudioEndpointMuted ? "是" : "否")}\n" +
                $"QEMU 播放会话    : {s.AudioSessionState}" +
                (s.AudioSessionFound ? $"  |  应用音量 {s.AudioSessionVolumePct:F0}%  |  静音={(s.AudioSessionMuted ? "是" : "否")}  |  实时峰值 {s.AudioSessionPeak:F4}" : "") + "\n" +
                $"宿主默认录音端点 : {s.AudioDefaultCaptureName}  |  {s.AudioDefaultCaptureMixFormat}  |  QEMU 录音会话={s.AudioCaptureSessionState}";

            _peakBar.Value = Math.Max(0, Math.Min(100, s.AudioSessionPeak * 100.0));
            _micPeakBar.Value = Math.Max(0, Math.Min(100, s.AudioDefaultCapturePeak * 100.0));

            if (s.AudioCaptureBtHfpRisk)
            {
                _txtBtWarning.Text = $"ℹ 提示：QEMU 当前正通过蓝牙耳机麦克风「{s.AudioCaptureEndpointName}」(16 kHz HFP) 采集音频；停止 macOS 录音后将自动恢复高音质立体声，或在 Windows 改用独立麦克风作为默认录音设备。";
                _txtBtWarning.Visibility = Visibility.Visible;
            }
            else
            {
                _txtBtWarning.Visibility = Visibility.Collapsed;
            }

            string rateStr = prof.AudioAutoSampleRate ? $"自动匹配宿主 (备用 {prof.AudioSampleRate} Hz)" : $"{prof.AudioSampleRate} Hz";
            _txtStatus.Text =
                $"音频开关与设备   : {(prof.Audio ? "已启用" : "已关闭")}  |  设备={prof.AudioDevice}  |  后端={prof.AudioBackend}  |  档位={prof.AudioProfile} ({prof.AudioFormat})\n" +
                $"采样率 / 输入    : {rateStr}  |  进程优先级={prof.QemuPriority}  |  麦克风输入={(prof.AudioInput ? "开启" : "关闭 (none)")}  |  追踪={(prof.AudioDiagTrace ? "开启" : "关闭")}\n" +
                $"QEMU 实测波形格式: {s.AudioDsoWaveFormat}  |  DirectSound 环形缓冲={dsoBufStr}\n" +
                $"客体 PCM 协商    : {s.AudioGuestPcmParams}  |  最近状态={s.AudioGuestPcmState}\n" +
                $"欠载 / 间隙计数  : {s.AudioUnderrunStatus}\n" +
                $"DirectSound 同步 : {trimStr}\n" +
                $"音频运行错误     : {s.AudioErrorCount} 次  |  最近={s.AudioLastError}\n" +
                $"RTP-MIDI / USB   : MIDI={(prof.Midi ? $"UDP {prof.MidiPort} (运行={s.MidiAlive})" : "关闭")}  |  USB透传={(prof.UsbPassthrough ? $"白名单 {prof.UsbWhitelist.Count} 项" : "关闭")}";
        }
    }
}
