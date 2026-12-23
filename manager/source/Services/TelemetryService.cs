using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class TelemetryService : IDisposable
    {
        private readonly ManagerConfig _cfg;
        private readonly ManagerLogger _logger;
        private readonly Func<ICoreAdapter> _adapterGetter;
        private readonly Func<GuestHubService> _guestHubGetter;
        private Timer _timer;
        private readonly object _sync = new object();
        private readonly List<TelemetrySnapshot> _history = new List<TelemetrySnapshot>();
        private const int MaxHistory = 360;
        private volatile bool _sampling;

        // CPU & IO delta tracking
        private ulong _prevIdle, _prevKernel, _prevUser;
        private bool _hasCpuPrev;
        private int _prevQemuPid;
        private TimeSpan _prevQemuCpu;
        private DateTime _prevQemuTime;
        private ulong _prevQemuReadBytes, _prevQemuWriteBytes;
        private long _prevNetRx, _prevNetTx;
        private DateTime _prevNetTime;
        private bool _hasNetPrev;

        // Incremental graphics log tracking
        private string _trackedQemuLog = "";
        private long _trackedLogOffset;
        private long _prevPresentFrames;
        private DateTime _prevPresentTime;
        private double? _lastPresentHz;
        private int? _lastDeclaredHz;
        private double? _lastGuestNewFps;
        private double? _lastHostUniqueFps;
        private double? _lastDupPct;
        private double? _lastAvgMs;
        private double? _lastP95Ms;
        private double? _lastP99Ms;
        private double? _lastAcqMs;
        private double? _lastPresMs;
        private long? _lastDropped;
        private long? _lastCoalesced;
        private string _lastPresentMode = "N/A";
        private string _lastGuestRes = "不可用";
        private string _lastSwapRes = "不可用";
        private int _swapRebuildCount;
        private int _vkErrCount;
        private int _devLostCount;

        // Incremental audio trace tracking from qemu.log (strictly real events, never faked)
        private int? _audioDsoBufBytes;
        private string _audioDsoWaveFmt = "N/A";
        private int? _audioDsoGaps;
        private long? _audioDsoMarginUs;
        private long? _audioDsoDriftMhz;
        private string _audioGuestPcmParams = "N/A";
        private string _audioGuestPcmState = "N/A";
        private int _audioErrCount;
        private string _audioLastErr = "无";

        public TelemetrySnapshot Latest { get; private set; } = new TelemetrySnapshot();
        public event Action<TelemetrySnapshot> Updated;

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME { public uint dwLowDateTime; public uint dwHighDateTime; }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessIoCounters(IntPtr hProcess, out IO_COUNTERS counters);

        public TelemetryService(ManagerConfig cfg, ManagerLogger logger, Func<ICoreAdapter> adapterGetter, Func<GuestHubService> guestHubGetter = null)
        {
            _cfg = cfg;
            _logger = logger;
            _adapterGetter = adapterGetter;
            _guestHubGetter = guestHubGetter;
        }

        public void Start()
        {
            int interval = Math.Max(500, Math.Min(10000, _cfg.TelemetryIntervalMs));
            _timer?.Dispose();
            _timer = new Timer(_ => SampleOnceSafe(), null, 150, interval);
        }

        public void SetInterval(int ms)
        {
            _cfg.TelemetryIntervalMs = Math.Max(500, Math.Min(10000, ms));
            _timer?.Change(200, _cfg.TelemetryIntervalMs);
        }

        public List<TelemetrySnapshot> GetHistory()
        {
            lock (_sync) { return new List<TelemetrySnapshot>(_history); }
        }

        public TelemetrySnapshot SampleNowSync()
        {
            SampleOnceSafe();
            return Latest;
        }

        public void ExportHistoryCsv(string path)
        {
            var list = GetHistory();
            var sb = new StringBuilder();
            sb.AppendLine("timestamp,host_cpu_pct,host_used_mem_gib,host_avail_mem_gib,host_avail_commit_gib,qemu_running,qemu_pid,qemu_cpu_pct,qemu_mem_mib,gpu_util_pct,gpu_vram_used_mib,gpu_temp_c,gpu_power_w,gpu_core_mhz,gpu_mem_mhz,pcie_replay,declared_hz,guest_new_fps,host_present_hz,host_unique_fps,dup_pct,p95_ms,p99_ms,present_mode,guest_res,swapchain_res,swapchain_rebuilds,host_net_rx_kbps,host_net_tx_kbps,guest_connected,guest_cpu_pct,guest_mem_used_gib");
            foreach (var s in list)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "{0:yyyy-MM-dd HH:mm:ss},{1:F1},{2:F2},{3:F2},{4:F2},{5},{6},{7:F1},{8:F1},{9:F0},{10:F0},{11:F1},{12:F2},{13:F0},{14:F0},{15},{16},{17},{18},{19},{20},{21},{22},{23},{24},{25},{26},{27:F1},{28:F1},{29},{30},{31}",
                    s.Timestamp, s.HostCpuPercent, s.HostUsedPhysGiB, s.HostAvailPhysGiB, s.HostAvailCommitGiB,
                    s.QemuRunning, s.QemuPid, s.QemuCpuPercent, s.QemuMemoryMiB,
                    s.GpuUtilPercent, s.GpuVramUsedMiB, s.GpuTempC, s.GpuPowerW, s.GpuCoreClockMHz, s.GpuMemClockMHz,
                    s.PcieReplayCount?.ToString() ?? "",
                    s.DeclaredRefreshHz?.ToString() ?? "",
                    s.GuestNewFps?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                    s.HostPresentHz?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                    s.HostUniqueFps?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                    s.DuplicateFramePct?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                    s.FrameTimeP95Ms?.ToString("F2", CultureInfo.InvariantCulture) ?? "",
                    s.FrameTimeP99Ms?.ToString("F2", CultureInfo.InvariantCulture) ?? "",
                    s.VulkanPresentMode,
                    s.GuestResolution, s.HostSwapchainResolution, s.SwapchainRebuildCount,
                    s.HostNetRxKBps, s.HostNetTxKBps,
                    s.GuestAgentConnected,
                    s.Guest?.CpuPercent?.ToString("F1", CultureInfo.InvariantCulture) ?? "",
                    s.Guest?.MemUsedGiB?.ToString("F2", CultureInfo.InvariantCulture) ?? ""));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private void SampleOnceSafe()
        {
            if (_sampling) return;
            _sampling = true;
            try
            {
                var snap = CollectSnapshot();
                lock (_sync)
                {
                    Latest = snap;
                    _history.Add(snap);
                    if (_history.Count > MaxHistory) _history.RemoveAt(0);
                }
                Updated?.Invoke(snap);
            }
            catch (Exception ex)
            {
                _logger.Warn("Telemetry", $"采样异常: {ex.Message}");
            }
            finally
            {
                _sampling = false;
            }
        }

        private TelemetrySnapshot CollectSnapshot()
        {
            var snap = new TelemetrySnapshot { Timestamp = DateTime.Now };
            var adapter = _adapterGetter?.Invoke();

            // 1. Host CPU & Memory (Real)
            snap.HostCpuPercent = ReadHostCpuPercent();
            var mem = SecurityService.ReadHostMemory();
            snap.HostTotalPhysGiB = mem.totalPhysGiB;
            snap.HostAvailPhysGiB = mem.availPhysGiB;
            snap.HostUsedPhysGiB = Math.Max(0, mem.totalPhysGiB - mem.availPhysGiB);
            snap.HostTotalCommitGiB = mem.totalCommitGiB;
            snap.HostAvailCommitGiB = mem.availCommitGiB;

            // 2. Verified SVMetal QEMU Process ONLY (never mistakes unrelated third-party QEMU processes)
            SampleQemuProcess(snap, adapter);

            // 3. RTX 5060 Ti GPU via nvidia-smi (Real, strictly scoped by UUID!)
            SampleNvidia5060Ti(snap);

            // 4. Guard CSV PCIe Replay + Monitor liveness + Disk + Audio profile + Graphics log
            if (adapter != null && adapter.Runtime.IsInstalled)
            {
                snap.MonitorAlive = SecurityService.IsMonitorAlive(adapter.Runtime.TiWorkPath, out _);
                SampleGuardCsvReplay(snap, adapter.GetLatestGuardCsv());
                SampleDisk(snap, adapter.Runtime.DiskPath);
                SampleGraphicsFromLogs(snap, adapter.GetLatestRunDir());

                var prof = adapter.ReadProfile();
                snap.AudioEnabled = prof.Audio;
                snap.AudioBackend = prof.Audio ? prof.AudioBackend : "已关闭";
                snap.AudioDevice = prof.Audio ? prof.AudioDevice : "已关闭";
                snap.AudioSampleRate = prof.AudioSampleRate;
                snap.AudioBufferSamples = prof.AudioBufferSamples;
                snap.AudioInputEnabled = prof.AudioInput;
                snap.AudioDiagTraceEnabled = prof.AudioDiagTrace;

                // Live local service TCP/UDP port checks
                snap.WebDavAlive = IsTcpPortListening(prof.FileSharePort);
                snap.TransferAlive = IsTcpPortListening(prof.DropPort);
                snap.MidiAlive = IsUdpPortListening(prof.MidiPort);
                snap.ClipboardAlive = snap.QemuRunning && prof.Clipboard;
            }

            // 4b. Unified Guest Hub & Real macOS Guest Telemetry (strictly N/A when disconnected!)
            var hub = _guestHubGetter?.Invoke();
            if (hub != null)
            {
                snap.GuestHubAlive = hub.IsRunning;
                snap.Guest = hub.GetSnapshotCopy();
                snap.GuestAgentConnected = snap.Guest.Connected;
            }

            // 4c. Real Windows CoreAudio COM endpoint & QEMU audio session peak inspection
            SampleWindowsCoreAudio(snap);

            // 5. Host Network NIC throughput (explicitly labeled Host NIC)
            SampleHostNetwork(snap);

            return snap;
        }

        private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

        private double ReadHostCpuPercent()
        {
            if (!GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user)) return 0;
            ulong i = ToUInt64(idle), k = ToUInt64(kernel), u = ToUInt64(user);
            if (!_hasCpuPrev)
            {
                _prevIdle = i; _prevKernel = k; _prevUser = u; _hasCpuPrev = true;
                return 0;
            }
            ulong di = i - _prevIdle, dk = k - _prevKernel, du = u - _prevUser;
            _prevIdle = i; _prevKernel = k; _prevUser = u;
            ulong total = dk + du;
            if (total == 0) return 0;
            double busy = (double)(total - di) * 100.0 / total;
            return Math.Max(0, Math.Min(100, busy));
        }

        private void SampleQemuProcess(TelemetrySnapshot snap, ICoreAdapter adapter)
        {
            Process qemu = null;
            try
            {
                string workDir = adapter?.Runtime?.TiWorkPath ?? Path.Combine(_cfg.SvmetalRoot, @"core\work");
                if (VmIdentityService.TryGetActiveSession(workDir, out var sess))
                {
                    qemu = Process.GetProcessById(sess.QemuPid);
                }
            }
            catch { qemu = null; }

            if (qemu == null)
            {
                _prevQemuPid = 0;
                snap.QemuRunning = false;
                snap.QemuGpuEngineActivity = "虚拟机未运行";
                return;
            }

            using (qemu)
            {
                snap.QemuRunning = true;
                snap.QemuPid = qemu.Id;
                try { snap.QemuMemoryMiB = qemu.WorkingSet64 / (1024.0 * 1024.0); } catch { }

                DateTime now = DateTime.UtcNow;
                TimeSpan cpu = TimeSpan.Zero;
                try { cpu = qemu.TotalProcessorTime; } catch { }

                ulong rBytes = 0, wBytes = 0;
                try
                {
                    if (GetProcessIoCounters(qemu.Handle, out IO_COUNTERS io))
                    {
                        rBytes = io.ReadTransferCount;
                        wBytes = io.WriteTransferCount;
                    }
                }
                catch { }

                if (_prevQemuPid == qemu.Id)
                {
                    double dt = (now - _prevQemuTime).TotalSeconds;
                    if (dt > 0.1)
                    {
                        double cpuMs = (cpu - _prevQemuCpu).TotalMilliseconds;
                        snap.QemuCpuPercent = Math.Max(0, Math.Min(100, cpuMs / (dt * 1000.0 * Environment.ProcessorCount) * 100.0));
                        snap.QemuDiskReadMBs = Math.Max(0, (rBytes - _prevQemuReadBytes) / (1024.0 * 1024.0 * dt));
                        snap.QemuDiskWriteMBs = Math.Max(0, (wBytes - _prevQemuWriteBytes) / (1024.0 * 1024.0 * dt));
                    }
                }
                _prevQemuPid = qemu.Id;
                _prevQemuCpu = cpu;
                _prevQemuTime = now;
                _prevQemuReadBytes = rBytes;
                _prevQemuWriteBytes = wBytes;
            }
        }

        private string ResolveTargetGpuUuid()
        {
            if (!string.IsNullOrWhiteSpace(_cfg.AllowedGpuUuid)) return _cfg.AllowedGpuUuid.Trim();
            try
            {
                string gpuJson = Path.Combine(_cfg.SvmetalRoot, @"core\config\gpu.json");
                if (File.Exists(gpuJson))
                {
                    var d = JsonHelper.ReadDictFile(gpuJson);
                    string u = JsonHelper.GetStr(d, "uuid", "");
                    if (!string.IsNullOrWhiteSpace(u) && !u.StartsWith("GPU-00000000"))
                        return u.Trim();
                }
            }
            catch { }
            return "";
        }

        private void SampleNvidia5060Ti(TelemetrySnapshot snap)
        {
            string smi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
            if (!File.Exists(smi)) return;
            string targetUuid = ResolveTargetGpuUuid();
            if (string.IsNullOrWhiteSpace(targetUuid))
            {
                snap.GpuName = "未配置 GPU UUID（请运行 core\\scripts\\Configure-Gpu.ps1）";
                return;
            }
            try
            {
                var psi = new ProcessStartInfo(smi,
                    $"--id={targetUuid} --query-gpu=name,uuid,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw,clocks.current.graphics,clocks.current.memory,pcie.link.gen.current,pcie.link.width.current --format=csv,noheader,nounits")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    string line = p.StandardOutput.ReadLine();
                    p.WaitForExit(3000);
                    if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(line)) return;
                    var parts = line.Split(',').Select(x => x.Trim()).ToArray();
                    if (parts.Length < 11) return;
                    snap.GpuAvailable = true;
                    snap.GpuName = parts[0];
                    snap.GpuUuid = parts[1];
                    snap.GpuUuidMatches = string.Equals(snap.GpuUuid, targetUuid, StringComparison.OrdinalIgnoreCase);
                    snap.GpuUtilPercent = ParseDbl(parts[2]);
                    snap.GpuVramUsedMiB = ParseDbl(parts[3]);
                    snap.GpuVramTotalMiB = ParseDbl(parts[4]);
                    snap.GpuTempC = ParseDbl(parts[5]);
                    snap.GpuPowerW = ParseDbl(parts[6]);
                    snap.GpuCoreClockMHz = ParseDbl(parts[7]);
                    snap.GpuMemClockMHz = ParseDbl(parts[8]);
                    snap.GpuPcieLink = $"Gen{parts[9]} x{parts[10]}";
                }

                if (snap.QemuRunning && snap.QemuPid > 0)
                {
                    var psi2 = new ProcessStartInfo(smi,
                        $"--id={targetUuid} --query-compute-apps=pid,used_gpu_memory --format=csv,noheader,nounits")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true
                    };
                    using (var p2 = Process.Start(psi2))
                    {
                        string all = p2.StandardOutput.ReadToEnd();
                        p2.WaitForExit(2000);
                        snap.QemuGpuEngineActivity = all.Contains(snap.QemuPid.ToString())
                            ? $"活跃 (PID {snap.QemuPid} 已绑定目标 NVIDIA GPU)"
                            : $"QEMU PID {snap.QemuPid} 运行中 (3D/WSI 渲染，GPU 总占用 {snap.GpuUtilPercent:F0}%)";
                    }
                }
            }
            catch { }
        }

        private static void SampleGuardCsvReplay(TelemetrySnapshot snap, string csvPath)
        {
            if (string.IsNullOrEmpty(csvPath) || !File.Exists(csvPath)) return;
            try
            {
                using (var fs = new FileStream(csvPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    string header = sr.ReadLine();
                    if (string.IsNullOrEmpty(header)) return;
                    var cols = header.Replace("\"", "").Split(',');
                    int idxRep = Array.IndexOf(cols, "replay_counter");
                    int idxRoll = Array.IndexOf(cols, "replay_rollover_counter");
                    if (idxRep < 0) return;

                    if (fs.Length > 4096) fs.Seek(-4096, SeekOrigin.End);
                    string tail = sr.ReadToEnd();
                    string last = tail.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                    if (string.IsNullOrEmpty(last) || last.StartsWith("time")) return;
                    var vals = last.Replace("\"", "").Split(',');
                    if (idxRep < vals.Length && long.TryParse(vals[idxRep], out long rep)) snap.PcieReplayCount = rep;
                    if (idxRoll >= 0 && idxRoll < vals.Length && long.TryParse(vals[idxRoll], out long roll)) snap.PcieReplayRollover = roll;
                }
            }
            catch { }
        }

        private static void SampleDisk(TelemetrySnapshot snap, string diskPath)
        {
            if (string.IsNullOrEmpty(diskPath) || !File.Exists(diskPath))
            {
                snap.DiskExists = false;
                return;
            }
            snap.DiskExists = true;
            snap.DiskActualGiB = new FileInfo(diskPath).Length / 1073741824.0;
        }

        private void SampleGraphicsFromLogs(TelemetrySnapshot snap, string latestRunDir)
        {
            if (string.IsNullOrEmpty(latestRunDir)) return;
            snap.ActiveRunName = Path.GetFileName(latestRunDir);
            string qlog = Path.Combine(latestRunDir, "qemu.log");
            if (!File.Exists(qlog)) return;

            if (!string.Equals(_trackedQemuLog, qlog, StringComparison.OrdinalIgnoreCase))
            {
                _trackedQemuLog = qlog;
                _trackedLogOffset = 0;
                _prevPresentFrames = 0;
                _prevPresentTime = DateTime.MinValue;
                _lastPresentHz = null;
                _lastDeclaredHz = null;
                _lastGuestNewFps = null;
                _lastHostUniqueFps = null;
                _lastDupPct = null;
                _lastAvgMs = null;
                _lastP95Ms = null;
                _lastP99Ms = null;
                _lastAcqMs = null;
                _lastPresMs = null;
                _lastDropped = null;
                _lastCoalesced = null;
                _lastPresentMode = "N/A";
                _lastGuestRes = "不可用";
                _lastSwapRes = "不可用";
                _swapRebuildCount = 0;
                _vkErrCount = 0;
                _devLostCount = 0;
                _audioDsoBufBytes = null;
                _audioDsoWaveFmt = "N/A";
                _audioDsoGaps = null;
                _audioDsoMarginUs = null;
                _audioDsoDriftMhz = null;
                _audioGuestPcmParams = "N/A";
                _audioGuestPcmState = "N/A";
                _audioErrCount = 0;
                _audioLastErr = "无";
            }

            try
            {
                using (var fs = new FileStream(qlog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < _trackedLogOffset) _trackedLogOffset = 0;
                    if (fs.Length > _trackedLogOffset)
                    {
                        fs.Seek(_trackedLogOffset, SeekOrigin.Begin);
                        using (var sr = new StreamReader(fs, Encoding.UTF8))
                        {
                            string chunk = sr.ReadToEnd();
                            _trackedLogOffset = fs.Position;
                            long newestFrame = _prevPresentFrames;

                            foreach (string line in chunk.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                            {
                                var mg = Regex.Match(line, @"preferred=(\d+x\d+)(?:\s+scale=(\d+)\s+mhz=(\d+))?");
                                if (mg.Success)
                                {
                                    _lastGuestRes = mg.Groups[1].Value;
                                    if (mg.Groups[3].Success && int.TryParse(mg.Groups[3].Value, out int mhz) && mhz >= 1000)
                                        _lastDeclaredHz = mhz / 1000;
                                }
                                var ms = Regex.Match(line, @"host_WSI_create=(\d+x\d+)\s+ok=(true|false)(?:\s+mode=(\w+))?");
                                if (ms.Success)
                                {
                                    _lastSwapRes = ms.Groups[1].Value;
                                    _swapRebuildCount++;
                                    if (ms.Groups[2].Value == "false") _vkErrCount++;
                                    if (ms.Groups[3].Success && !string.IsNullOrEmpty(ms.Groups[3].Value))
                                        _lastPresentMode = ms.Groups[3].Value;
                                }
                                // Parse v0.8.0 honest anti-forgery SV080 perf telemetry line
                                if (line.Contains("SV080 perf "))
                                {
                                    var mp = Regex.Match(line,
                                        @"declared_hz=(\d+)\s+guest_new_fps=([\d.]+)\s+host_present_fps=([\d.]+)\s+host_unique_fps=([\d.]+)\s+dup_pct=([\d.]+)\s+avg_ms=([\d.]+)\s+p95_ms=([\d.]+)\s+p99_ms=([\d.]+)\s+acq_ms=([\d.]+)\s+pres_ms=([\d.]+)\s+dropped=(\d+)\s+coalesced=(\d+)\s+mode=(\w+)");
                                    if (mp.Success)
                                    {
                                        _lastDeclaredHz = int.Parse(mp.Groups[1].Value, CultureInfo.InvariantCulture);
                                        _lastGuestNewFps = ParseDbl(mp.Groups[2].Value);
                                        _lastPresentHz = ParseDbl(mp.Groups[3].Value);
                                        _lastHostUniqueFps = ParseDbl(mp.Groups[4].Value);
                                        _lastDupPct = ParseDbl(mp.Groups[5].Value);
                                        _lastAvgMs = ParseDbl(mp.Groups[6].Value);
                                        _lastP95Ms = ParseDbl(mp.Groups[7].Value);
                                        _lastP99Ms = ParseDbl(mp.Groups[8].Value);
                                        _lastAcqMs = ParseDbl(mp.Groups[9].Value);
                                        _lastPresMs = ParseDbl(mp.Groups[10].Value);
                                        _lastDropped = long.Parse(mp.Groups[11].Value, CultureInfo.InvariantCulture);
                                        _lastCoalesced = long.Parse(mp.Groups[12].Value, CultureInfo.InvariantCulture);
                                        _lastPresentMode = mp.Groups[13].Value;
                                    }
                                }
                                var mf = Regex.Match(line, @"frame=(\d+)");
                                if (mf.Success && long.TryParse(mf.Groups[1].Value, out long fnum) && fnum > newestFrame)
                                    newestFrame = fnum;
                                if (line.IndexOf("DEVICE_LOST", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    line.IndexOf("was lost at", StringComparison.OrdinalIgnoreCase) >= 0)
                                    _devLostCount++;
                                else if (line.IndexOf("VK_ERROR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                         line.IndexOf("VK_TIMEOUT", StringComparison.OrdinalIgnoreCase) >= 0)
                                    _vkErrCount++;

                                // Parse real QEMU audio trace & dsound diagnostic lines
                                if (line.Contains("dsound_buffer_bytes "))
                                {
                                    var mb = Regex.Match(line, @"caps_bytes=(\d+)");
                                    if (mb.Success && int.TryParse(mb.Groups[1].Value, out int cb)) _audioDsoBufBytes = cb;
                                }
                                else if (line.Contains("dsound_wave_format "))
                                {
                                    var mw = Regex.Match(line, @"nChannels=(\d+),\s*nSamplesPerSec=(\d+).*wBitsPerSample=(\d+)");
                                    if (mw.Success) _audioDsoWaveFmt = $"{mw.Groups[2].Value} Hz / {mw.Groups[1].Value} ch / {mw.Groups[3].Value} bit";
                                }
                                else if (line.Contains("dsound_place_out "))
                                {
                                    var mgap = Regex.Match(line, @"gaps=(\d+)");
                                    if (mgap.Success && int.TryParse(mgap.Groups[1].Value, out int g))
                                        _audioDsoGaps = _audioDsoGaps.HasValue ? Math.Max(_audioDsoGaps.Value, g) : g;
                                }
                                else if (line.Contains("dsound_trim "))
                                {
                                    var ml = Regex.Match(line, @"least_us=(-?\d+)");
                                    var md = Regex.Match(line, @"drift_mhz=(-?\d+)");
                                    if (ml.Success && long.TryParse(ml.Groups[1].Value, out long lu)) _audioDsoMarginUs = lu;
                                    if (md.Success && long.TryParse(md.Groups[1].Value, out long dm)) _audioDsoDriftMhz = dm;
                                }
                                else if (line.Contains("virtio_snd_pcm_params "))
                                {
                                    int idx = line.IndexOf("virtio_snd_pcm_params ", StringComparison.Ordinal);
                                    _audioGuestPcmParams = line.Substring(idx + 22).Trim();
                                }
                                else if (line.Contains("virtio_snd_pcm_state "))
                                {
                                    int idx = line.IndexOf("virtio_snd_pcm_state ", StringComparison.Ordinal);
                                    _audioGuestPcmState = line.Substring(idx + 21).Trim();
                                }
                                else if (line.Contains("dsound:") && (line.Contains("unavailable") || line.Contains("recovered") || line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0))
                                {
                                    if (line.Contains("unavailable") || line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0) _audioErrCount++;
                                    _audioLastErr = line.Length > 140 ? line.Substring(line.Length - 140) : line;
                                }
                            }

                            DateTime now = DateTime.UtcNow;
                            if (!_lastHostUniqueFps.HasValue && newestFrame > _prevPresentFrames && _prevPresentTime != DateTime.MinValue)
                            {
                                double dt = (now - _prevPresentTime).TotalSeconds;
                                if (dt > 0.2)
                                    _lastPresentHz = (newestFrame - _prevPresentFrames) / dt;
                            }
                            if (newestFrame > _prevPresentFrames)
                            {
                                _prevPresentFrames = newestFrame;
                                _prevPresentTime = now;
                            }
                        }
                    }
                }
            }
            catch { }

            snap.GuestResolution = _lastGuestRes;
            snap.HostSwapchainResolution = _lastSwapRes;
            snap.DeclaredRefreshHz = _lastDeclaredHz;
            snap.GuestNewFps = _lastGuestNewFps;
            snap.HostUniqueFps = _lastHostUniqueFps;
            snap.DuplicateFramePct = _lastDupPct;
            snap.FrameTimeAvgMs = _lastAvgMs;
            snap.FrameTimeP95Ms = _lastP95Ms;
            snap.FrameTimeP99Ms = _lastP99Ms;
            snap.PresentAcquireMs = _lastAcqMs;
            snap.PresentSubmitMs = _lastPresMs;
            snap.DroppedFrames = _lastDropped;
            snap.CoalescedFrames = _lastCoalesced;
            snap.VulkanPresentMode = _lastPresentMode;
            snap.SwapchainRebuildCount = _swapRebuildCount;
            snap.VulkanErrorCount = _vkErrCount;
            snap.DeviceLostCount = _devLostCount;
            snap.AudioDsoBufferBytes = _audioDsoBufBytes;
            snap.AudioDsoWaveFormat = _audioDsoWaveFmt;
            snap.AudioDsoGaps = _audioDsoGaps;
            snap.AudioDsoMarginUs = _audioDsoMarginUs;
            snap.AudioDsoDriftMhz = _audioDsoDriftMhz;
            snap.AudioGuestPcmParams = _audioGuestPcmParams;
            snap.AudioGuestPcmState = _audioGuestPcmState;
            snap.AudioErrorCount = _audioErrCount;
            snap.AudioLastError = _audioLastErr;
            if (_audioDsoGaps.HasValue)
                snap.AudioUnderrunStatus = $"实测 DirectSound 间隙/欠载：{_audioDsoGaps.Value} 次（来源：QEMU dsound_place_out）";
            else
                snap.AudioUnderrunStatus = "N/A（尚未收到 QEMU dsound_place_out 追踪事件）";

            if (snap.QemuRunning && _lastPresentHz.HasValue && _lastPresentHz.Value > 0.05)
            {
                snap.HostPresentHz = _lastPresentHz;
                snap.HostFrameTimeMs = _lastAvgMs ?? (1000.0 / _lastPresentHz.Value);
            }
        }

        private static void SampleWindowsCoreAudio(TelemetrySnapshot snap)
        {
            var ca = CoreAudioProbe.Probe(snap.QemuRunning ? snap.QemuPid : 0);
            if (!ca.Available) return;
            snap.AudioEndpointName = ca.DefaultRenderName;
            snap.AudioEndpointMixFormat = ca.DefaultRenderMixFormat;
            snap.AudioEndpointVolumePct = ca.DefaultRenderVolumePct;
            snap.AudioEndpointMuted = ca.DefaultRenderMuted;
            snap.AudioSessionFound = ca.QemuRenderSessionFound;
            snap.AudioSessionState = ca.QemuRenderSessionFound ? ca.QemuRenderState : (snap.QemuRunning ? "未创建播放会话" : "虚拟机未运行");
            snap.AudioSessionVolumePct = ca.QemuRenderVolumePct;
            snap.AudioSessionMuted = ca.QemuRenderMuted;
            snap.AudioSessionPeak = ca.QemuRenderPeak;
            snap.AudioCaptureBtHfpRisk = ca.QemuCaptureBtHfpRisk;
            snap.AudioCaptureEndpointName = ca.QemuCaptureEndpointName;
            snap.AudioDefaultCaptureName = ca.DefaultCaptureName;
            snap.AudioDefaultCaptureMixFormat = ca.DefaultCaptureMixFormat;
            snap.AudioDefaultCaptureVolumePct = ca.DefaultCaptureVolumePct;
            snap.AudioDefaultCaptureMuted = ca.DefaultCaptureMuted;
            snap.AudioDefaultCapturePeak = ca.DefaultCapturePeak;
            snap.AudioMicPrivacyAllowed = ca.MicPrivacyAllowed;
            snap.AudioCaptureSessionFound = ca.QemuCaptureSessionFound;
            snap.AudioCaptureSessionState = ca.QemuCaptureSessionFound ? ca.QemuCaptureState : (snap.QemuRunning ? "未创建录音会话" : "虚拟机未运行");
        }

        private void SampleHostNetwork(TelemetrySnapshot snap)
        {
            try
            {
                long rx = 0, tx = 0;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var st = ni.GetIPv4Statistics();
                    rx += st.BytesReceived;
                    tx += st.BytesSent;
                }
                DateTime now = DateTime.UtcNow;
                if (_hasNetPrev)
                {
                    double dt = (now - _prevNetTime).TotalSeconds;
                    if (dt > 0.1)
                    {
                        snap.HostNetRxKBps = Math.Max(0, (rx - _prevNetRx) / (1024.0 * dt));
                        snap.HostNetTxKBps = Math.Max(0, (tx - _prevNetTx) / (1024.0 * dt));
                    }
                }
                _prevNetRx = rx; _prevNetTx = tx; _prevNetTime = now; _hasNetPrev = true;
            }
            catch { }
        }

        public static bool IsTcpPortListening(int port)
        {
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(ep => ep.Port == port);
            }
            catch { return false; }
        }

        public static bool IsUdpPortListening(int port)
        {
            try
            {
                return IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(ep => ep.Port == port);
            }
            catch { return false; }
        }

        private static double ParseDbl(string s)
        {
            double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v);
            return v;
        }

        public void Dispose()
        {
            _timer?.Dispose();
        }
    }
}
