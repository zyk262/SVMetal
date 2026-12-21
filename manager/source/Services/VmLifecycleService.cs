using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class VmLifecycleService
    {
        private readonly ManagerLogger _logger;
        private readonly SecurityService _security;
        private readonly TelemetryService _telemetry;
        private readonly object _stateLock = new object();

        public VmState State { get; private set; } = VmState.Stopped;
        public string StatusDetail { get; private set; } = "就绪";
        public string LastLaunchMode { get; private set; } = "";
        public event Action<VmState, string> StateChanged;

        public VmLifecycleService(ManagerLogger logger, SecurityService security, TelemetryService telemetry)
        {
            _logger = logger;
            _security = security;
            _telemetry = telemetry;
        }

        public void SetState(VmState state, string detail)
        {
            bool changed;
            lock (_stateLock)
            {
                changed = (State != state) || !string.Equals(StatusDetail, detail, StringComparison.Ordinal);
                State = state;
                StatusDetail = detail;
            }
            if (changed)
            {
                _logger.Info("Lifecycle", $"状态切换 -> {state.ToDisplayName()} ({detail})");
                StateChanged?.Invoke(state, detail);
            }
        }

        /// <summary>
        /// Re-detects running QEMU / STOP lock / disk state on Manager startup or Core version switch.
        /// Guarantees restarting Manager re-attaches cleanly to an already-running VM without disturbing it!
        /// </summary>
        public VmState ReconcileState(ICoreAdapter adapter)
        {
            var rt = adapter.Runtime;
            if (!rt.IsInstalled)
            {
                SetState(VmState.Unprepared, "所选 Core 版本目录未安装");
                return State;
            }
            if (File.Exists(Path.Combine(rt.TiWorkPath, "STOP.txt")))
            {
                SetState(VmState.SecurityLocked, "存在 STOP.txt 安全保护锁，禁止启动");
                return State;
            }
            bool qemuAlive = Process.GetProcessesByName("qemu-system-x86_64").Length > 0;
            if (qemuAlive)
            {
                int pid = Process.GetProcessesByName("qemu-system-x86_64")[0].Id;
                SetState(VmState.Running, $"已接管运行中的 QEMU 进程 (PID {pid})");
                return State;
            }
            if (State == VmState.Running || State == VmState.Stopping)
            {
                // Detect whether VM exited cleanly or abnormally
                string latest = adapter.GetLatestRunDir();
                bool bad = false;
                if (!string.IsNullOrEmpty(latest))
                {
                    if (File.Exists(Path.Combine(latest, "ALERT"))) bad = true;
                    string exitP = Path.Combine(latest, "exit.txt");
                    if (File.Exists(exitP))
                    {
                        string t = File.ReadAllText(exitP).Trim();
                        if (!t.StartsWith("0 ")) bad = true;
                    }
                }
                if (bad)
                {
                    SetState(VmState.AbnormalExit, "检测到虚拟机异常退出，请查看日志中心与安全中心");
                    return State;
                }
            }
            if (!rt.DiskReady)
            {
                SetState(VmState.Unprepared, "独立虚拟磁盘尚未冷复制（支持无盘 Firmware，启动真实 macOS 前请先准备磁盘）");
                return State;
            }
            SetState(VmState.Stopped, "虚拟机已关闭，随时可启动");
            return State;
        }

        /// <summary>
        /// Launches Watch-NVIDIA.ps1 as an INDEPENDENT elevated process (normal UAC confirmation,
        /// NOT tied to Manager PID so closing Manager GUI never stops hardware safety monitoring!).
        /// </summary>
        public bool LaunchIndependentAdminMonitor(ICoreAdapter adapter)
        {
            var rt = adapter.Runtime;
            if (SecurityService.IsMonitorAlive(rt.TiWorkPath, out _))
            {
                _logger.Info("Lifecycle", "独立管理员安全监控已在运行中");
                return true;
            }
            SetState(VmState.StartingMonitor, "请求 UAC 启动独立管理员监控 (Watch-NVIDIA.ps1)...");
            string watchPs1 = Path.Combine(rt.TiOutputPath, "Watch-NVIDIA.ps1");
            if (!File.Exists(watchPs1))
            {
                SetState(VmState.AbnormalExit, $"未找到 {watchPs1}");
                return false;
            }
            try
            {
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                var psi = new ProcessStartInfo(ps, $"-NoProfile -ExecutionPolicy Bypass -File \"{watchPs1}\"")
                {
                    WorkingDirectory = rt.TiOutputPath,
                    UseShellExecute = true,
                    Verb = "runas", // Standard UAC elevation ONLY for the safety monitor
                    WindowStyle = ProcessWindowStyle.Minimized
                };
                Process.Start(psi);
                // Wait up to 12 seconds for guard.alive
                for (int i = 0; i < 40; i++)
                {
                    Thread.Sleep(300);
                    if (SecurityService.IsMonitorAlive(rt.TiWorkPath, out _))
                    {
                        _logger.Info("Lifecycle", "独立管理员安全监控启动成功，guard.alive 心跳正常");
                        ReconcileState(adapter);
                        return true;
                    }
                }
                SetState(VmState.Stopped, "等待管理员监控心跳超时（用户取消 UAC 或监控未就绪）");
                return false;
            }
            catch (Exception ex)
            {
                _logger.Warn("Lifecycle", $"启动管理员监控失败或被用户取消 UAC: {ex.Message}");
                ReconcileState(adapter);
                return false;
            }
        }

        /// <summary>
        /// Runs the complete safe launch pipeline (Check / Firmware / Guest / SafeMode).
        /// Strictly enforces single-instance QEMU, STOP lock, GPU UUID/idle, memory, and independent monitor.
        /// </summary>
        public async Task<(bool ok, string message)> LaunchAsync(ICoreAdapter adapter, string mode, bool safeMode720p = false)
        {
            var rt = adapter.Runtime;
            if (rt.Manifest.IsReadOnlyBaseline || !rt.Manifest.AllowLaunch)
                return (false, $"禁止启动冻结基线 {rt.Manifest.Id}，请切换至独立开发版本。");

            if (Process.GetProcessesByName("qemu-system-x86_64").Length > 0)
                return (false, "检测到 QEMU 已在运行中，已阻止重复启动。");

            if (File.Exists(Path.Combine(rt.TiWorkPath, "STOP.txt")))
            {
                SetState(VmState.SecurityLocked, "存在 STOP.txt 安全锁，已阻止启动");
                return (false, "当前版本存在 STOP.txt 安全锁，请先在「安全中心」排查原因，禁止绕过或自动清锁。");
            }

            if (mode == "Guest")
            {
                if (!File.Exists(rt.DiskPath))
                {
                    SetState(VmState.Unprepared, $"缺少可写虚拟磁盘：{rt.DiskPath}");
                    return (false, "尚未准备或关联虚拟磁盘，请先前往「磁盘管理」执行零复制迁移或冷复制。");
                }
                string lockPath = rt.DiskPath + ".svmetal.lock";
                if (File.Exists(lockPath))
                {
                    string lockTxt = "";
                    try { lockTxt = File.ReadAllText(lockPath, Encoding.UTF8).Trim(); } catch { }
                    if (Process.GetProcessesByName("qemu-system-x86_64").Length > 0)
                    {
                        return (false, $"磁盘独占写锁生效中 ({lockTxt})，严禁多个 QEMU 实例并发写入同一虚拟磁盘！");
                    }
                }
            }

            SetState(VmState.SecurityChecking, $"正在执行 {mode} 启动前安全预检...");
            var snap = await Task.Run(() => _telemetry.SampleNowSync());
            var audit = _security.RunFullAudit(adapter, snap, requireDiskAndMonitor: true);

            // Auto-prompt UAC for independent admin monitor if that's the only missing gate
            if (!SecurityService.IsMonitorAlive(rt.TiWorkPath, out _))
            {
                bool monOk = await Task.Run(() => LaunchIndependentAdminMonitor(adapter));
                if (!monOk) return (false, "独立管理员监控未就绪，已中止启动。");
                snap = await Task.Run(() => _telemetry.SampleNowSync());
                audit = _security.RunFullAudit(adapter, snap, requireDiskAndMonitor: true);
            }

            var blockers = audit.Items.Where(i => i.Blocking && !i.Passed).ToList();
            if (blockers.Count > 0)
            {
                string reasons = string.Join("；", blockers.Select(b => $"{b.Name}: {b.Detail}"));
                ReconcileState(adapter);
                return (false, "安全检查未通过：" + reasons);
            }

            if (safeMode720p)
            {
                _logger.Info("Lifecycle", "安全模式启动：应用最小安全 720p 回退配置");
                await Task.Run(() => adapter.ResetToSafe720p());
            }

            // Ensure passing Check & Firmware evidence exists before Guest launch
            if (mode == "Guest")
            {
                var prof = adapter.ReadProfile();
                string chk = Path.Combine(rt.TiWorkPath, "passed-Check.txt");
                string fwHz = Path.Combine(rt.TiWorkPath, $"passed-A-{prof.GuestMode}-{prof.RefreshHz}hz.txt");
                string fwLegacy = Path.Combine(rt.TiWorkPath, $"passed-A-{prof.GuestMode}.txt");
                bool fwOk = File.Exists(fwHz) || (prof.RefreshHz == 60 && File.Exists(fwLegacy));
                if (!File.Exists(chk))
                {
                    var rChk = await RunNvModeQuietAsync(adapter, "Check");
                    if (!rChk.ok) return rChk;
                }
                if (!fwOk)
                {
                    var rFw = await RunNvModeQuietAsync(adapter, "Firmware");
                    if (!rFw.ok) return rFw;
                }
            }

            LastLaunchMode = mode;
            SetState(VmState.Starting, $"正通过 Medium Integrity 令牌启动 {rt.Manifest.Id} ({mode})...");
            if (mode == "Guest")
            {
                // Start Guest via NVIDIA-Mode.cmd Guest (medium integrity, drops admin token cleanly)
                string nvCmd = Path.Combine(rt.TiOutputPath, "NVIDIA-Mode.cmd");
                var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{nvCmd}\" Guest\"")
                {
                    WorkingDirectory = rt.TiOutputPath,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                Process.Start(psi);

                // Wait up to 20s for QEMU process to appear
                bool appeared = await Task.Run(() =>
                {
                    for (int i = 0; i < 50; i++)
                    {
                        Thread.Sleep(400);
                        if (File.Exists(Path.Combine(rt.TiWorkPath, "STOP.txt"))) return false;
                        if (Process.GetProcessesByName("qemu-system-x86_64").Length > 0) return true;
                    }
                    return false;
                });

                if (appeared)
                {
                    SetState(VmState.Running, $"真实 macOS 虚拟机运行中 ({rt.Manifest.Id})");
                    return (true, "虚拟机已通过 Medium Integrity 通道启动。");
                }
                ReconcileState(adapter);
                return (false, "未在 20 秒内检测到 QEMU 进程，请检查「日志中心」与 permission-Guest.log。");
            }
            else
            {
                return await RunNvModeQuietAsync(adapter, mode);
            }
        }

        private async Task<(bool ok, string message)> RunNvModeQuietAsync(ICoreAdapter adapter, string mode)
        {
            var rt = adapter.Runtime;
            string nvCmd = Path.Combine(rt.TiOutputPath, "NVIDIA-Mode.cmd");
            string permLog = Path.Combine(rt.TiOutputPath, $"permission-{mode}.log");
            int prevLines = File.Exists(permLog) ? File.ReadAllLines(permLog).Length : 0;

            var psi = new ProcessStartInfo("cmd.exe", $"/c \"\"{nvCmd}\" {mode} Quiet\"")
            {
                WorkingDirectory = rt.TiOutputPath,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);

            return await Task.Run(() =>
            {
                DateTime deadline = DateTime.Now.AddSeconds(60);
                while (DateTime.Now < deadline)
                {
                    Thread.Sleep(400);
                    if (File.Exists(Path.Combine(rt.TiWorkPath, "STOP.txt")))
                    {
                        SetState(VmState.SecurityLocked, $"{mode} 触发 STOP.txt 安全锁");
                        return (false, $"{mode} 触发 STOP.txt 安全锁，请立即核查日志。");
                    }
                    if (File.Exists(permLog))
                    {
                        string[] lines;
                        try { lines = File.ReadAllLines(permLog); } catch { continue; }
                        if (lines.Length > prevLines)
                        {
                            for (int i = prevLines; i < lines.Length; i++)
                            {
                                if (lines[i].StartsWith($"DONE {mode} "))
                                {
                                    ReconcileState(adapter);
                                    return (true, $"{mode} 验证通过 ({lines[i]})");
                                }
                                if (lines[i].StartsWith("FAILED "))
                                {
                                    SetState(VmState.AbnormalExit, lines[i]);
                                    return (false, lines[i]);
                                }
                            }
                        }
                    }
                }
                ReconcileState(adapter);
                return (false, $"{mode} 等待完成超时 (60s)");
            });
        }

        /// <summary>
        /// Graceful shutdown via ACPI / QMP system_powerdown (never force-kills QEMU by default!).
        /// </summary>
        public async Task<(bool ok, string message)> RequestGracefulShutdownAsync(ICoreAdapter adapter)
        {
            var procs = Process.GetProcessesByName("qemu-system-x86_64");
            if (procs.Length == 0)
            {
                ReconcileState(adapter);
                return (true, "虚拟机当前未运行。");
            }
            SetState(VmState.Stopping, "正在向客体发送 ACPI / QMP 优雅关机请求...");

            // Locate active QMP TCP port from latest run's cmd.json
            int qmpPort = FindLatestQmpPort(adapter);
            if (qmpPort > 0)
            {
                bool sent = await Task.Run(() => TrySendQmpCommand(qmpPort, "system_powerdown"));
                if (sent)
                {
                    _logger.Info("Lifecycle", $"已通过本地 QMP (127.0.0.1:{qmpPort}) 发送 system_powerdown");
                    return (true, $"已通过 QMP (127.0.0.1:{qmpPort}) 发送 ACPI 正常关机信号，等待 macOS 客体完成关机（绝不默认强杀进程）。");
                }
            }

            // Fallback: send WM_CLOSE to QEMU SDL window so Reims shows graceful Turn Off prompt without force-killing
            try
            {
                foreach (var p in procs)
                {
                    if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
                    p.Dispose();
                }
                return (true, "已向虚拟机窗口发送正常关闭请求（请在 macOS 内执行关机或确认关闭弹窗；管理器不会强制结束 QEMU）。");
            }
            catch (Exception ex)
            {
                return (false, $"发送优雅关机请求失败: {ex.Message}");
            }
        }

        private static int FindLatestQmpPort(ICoreAdapter adapter)
        {
            string latest = adapter.GetLatestRunDir();
            if (string.IsNullOrEmpty(latest)) return 0;
            string cmdPath = Path.Combine(latest, "cmd.json");
            if (!File.Exists(cmdPath)) return 0;
            try
            {
                string raw = File.ReadAllText(cmdPath, Encoding.UTF8);
                var m = Regex.Match(raw, @"tcp:127\.0\.0\.1:(\d+)");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int port)) return port;
            }
            catch { }
            return 0;
        }

        private static bool TrySendQmpCommand(int port, string executeCmd)
        {
            try
            {
                using (var cli = new TcpClient())
                {
                    var ar = cli.BeginConnect("127.0.0.1", port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(1500)) return false;
                    cli.EndConnect(ar);
                    cli.ReceiveTimeout = 2000;
                    cli.SendTimeout = 2000;
                    using (var ns = cli.GetStream())
                    using (var sr = new StreamReader(ns, Encoding.UTF8))
                    using (var sw = new StreamWriter(ns, new UTF8Encoding(false)) { AutoFlush = true })
                    {
                        sr.ReadLine(); // greeting
                        sw.WriteLine("{\"execute\":\"qmp_capabilities\"}");
                        sr.ReadLine();
                        sw.WriteLine($"{{\"execute\":\"{executeCmd}\"}}");
                        sr.ReadLine();
                        return true;
                    }
                }
            }
            catch { return false; }
        }
    }
}
