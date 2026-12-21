using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class SecurityService
    {
        private readonly ManagerConfig _cfg;
        private readonly ManagerLogger _logger;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint STILL_ACTIVE = 259;
        public const double MonitorHeartbeatTimeoutSeconds = 15.0;
        public const double MonitorHeartbeatWarnSeconds = 5.0;

        public SecurityService(ManagerConfig cfg, ManagerLogger logger)
        {
            _cfg = cfg;
            _logger = logger;
        }

        public static (double totalPhysGiB, double availPhysGiB, double totalCommitGiB, double availCommitGiB) ReadHostMemory()
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (!GlobalMemoryStatusEx(ref ms)) return (0, 0, 0, 0);
            const double gib = 1024.0 * 1024.0 * 1024.0;
            return (ms.ullTotalPhys / gib, ms.ullAvailPhys / gib, ms.ullTotalPageFile / gib, ms.ullAvailPageFile / gib);
        }

        public static bool IsProcessAlive(int pid)
        {
            if (pid <= 0) return false;
            IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                // ERROR_ACCESS_DENIED (5) means process exists (e.g. elevated/protected).
                return err == 5;
            }
            try
            {
                if (!GetExitCodeProcess(handle, out uint code)) return false;
                return code == STILL_ACTIVE;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        public static bool IsMonitorAlive(string tiWorkPath, out double ageSeconds)
        {
            return IsMonitorAlive(tiWorkPath, out ageSeconds, out _, out _);
        }

        private static string ReadAllTextShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        public static bool IsMonitorAlive(string tiWorkPath, out double ageSeconds, out int monitorPid, out string statusDetail)
        {
            ageSeconds = 9999;
            monitorPid = 0;
            statusDetail = "未运行（无 guard.alive 心跳文件）";
            string p = Path.Combine(tiWorkPath, "guard.alive");
            if (!File.Exists(p)) return false;

            try
            {
                string raw = ReadAllTextShared(p);
                foreach (string line in raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                    {
                        monitorPid = parsed;
                        break;
                    }
                }
            }
            catch { }

            ageSeconds = (DateTime.UtcNow - File.GetLastWriteTimeUtc(p)).TotalSeconds;
            if (ageSeconds < 0 && ageSeconds > -300) ageSeconds = 0; // tolerate small wall-clock step-back while PID is verified

            if (monitorPid > 0 && !IsProcessAlive(monitorPid))
            {
                statusDetail = $"监控进程已退出（PID {monitorPid} 不再存活，最后心跳 {ageSeconds:F1}s 前）";
                return false;
            }

            if (ageSeconds > MonitorHeartbeatTimeoutSeconds)
            {
                statusDetail = monitorPid > 0
                    ? $"心跳超时（PID {monitorPid} 存活但心跳 {ageSeconds:F1}s > {MonitorHeartbeatTimeoutSeconds:F0}s）"
                    : $"心跳超时（{ageSeconds:F1}s > {MonitorHeartbeatTimeoutSeconds:F0}s）";
                return false;
            }

            string pidTag = monitorPid > 0 ? $"PID {monitorPid}，" : "";
            string delayNote = ageSeconds > MonitorHeartbeatWarnSeconds ? " [轻微延迟]" : "";
            statusDetail = $"运行中（{pidTag}guard.alive 心跳 {ageSeconds:F1}s 前，容差 {MonitorHeartbeatTimeoutSeconds:F0}s）{delayNote}";
            return true;
        }

        public SecurityCheckReport RunFullAudit(ICoreAdapter adapter, TelemetrySnapshot latestTelemetry, bool requireDiskAndMonitor = false)
        {
            var report = new SecurityCheckReport { CheckedAt = DateTime.Now };
            var rt = adapter.Runtime;

            // 1. Frozen baseline protection
            if (rt.Manifest.IsReadOnlyBaseline || !rt.Manifest.AllowLaunch)
            {
                report.Items.Add(new SecurityCheckItem
                {
                    Name = "冻结基线只读保护",
                    Passed = false,
                    Blocking = true,
                    Detail = $"{rt.Manifest.Id} 为只读基线，严禁启动或修改",
                    Advice = "请在「版本管理」切换至 v0.7.9.1 或其他独立开发版本。"
                });
            }
            else
            {
                report.Items.Add(new SecurityCheckItem
                {
                    Name = "版本隔离保护",
                    Passed = rt.IsInstalled,
                    Blocking = true,
                    Detail = rt.IsInstalled ? $"独立目录 {rt.Manifest.RelativeRoot}，未触碰冻结基线" : "当前所选版本目录不存在",
                    Advice = rt.IsInstalled ? "" : "请选择已安装的 Core 版本。"
                });
            }

            // 2. STOP.txt lock check (NEVER auto-clear!)
            string activeStop = Path.Combine(rt.TiWorkPath, "STOP.txt");
            bool activeLocked = File.Exists(activeStop);
            if (activeLocked)
            {
                string why = "";
                try { why = ReadAllTextShared(activeStop).Trim().Replace("\r\n", " | "); } catch { }
                report.StopLocks.Add($"[当前版本] {activeStop}: {why}");
            }
            // Also list historical STOP.txt read-only for visibility
            try
            {
                string baseDir = Path.Combine(_cfg.SvmetalRoot, "baseline");
                if (Directory.Exists(baseDir))
                {
                    foreach (string f in Directory.GetFiles(baseDir, "STOP.txt", SearchOption.AllDirectories))
                        report.StopLocks.Add($"[历史只读锁] {f}");
                }
            }
            catch { }

            report.Items.Add(new SecurityCheckItem
            {
                Name = "当前版本 STOP.txt 安全锁",
                Passed = !activeLocked,
                Blocking = true,
                Detail = activeLocked ? $"存在安全锁：{activeStop}" : "无 STOP 锁（历史只读保护锁均保留原样）",
                Advice = activeLocked ? "请先在「日志中心」排查故障原因，由人工确认后再决定处置，管理器绝不自动清锁。" : ""
            });

            // 3. GPU UUID & RTX 5060 Ti limits
            bool gpuOk = latestTelemetry != null && latestTelemetry.GpuAvailable && latestTelemetry.GpuUuidMatches;
            bool gpuIdle = gpuOk && latestTelemetry.GpuUtilPercent <= 10.0 && latestTelemetry.GpuPowerW <= 45.0;
            bool gpuSafeLimits = gpuOk && latestTelemetry.GpuTempC < 75.0 && (latestTelemetry.PcieReplayCount ?? 0) == 0;
            report.Items.Add(new SecurityCheckItem
            {
                Name = "目标 NVIDIA GPU UUID 锁定",
                Passed = gpuOk,
                Blocking = true,
                Detail = gpuOk ? $"{latestTelemetry.GpuName} ({latestTelemetry.GpuUuid})" : $"未检测到指定 UUID ({_cfg.AllowedGpuUuid})",
                Advice = gpuOk ? "" : "仅允许用户配置的目标 NVIDIA GPU UUID，请先运行 core\\scripts\\Configure-Gpu.ps1 或在「系统设置」中配置。"
            });
            report.Items.Add(new SecurityCheckItem
            {
                Name = "目标 GPU 安全与空闲门槛",
                Passed = gpuSafeLimits && (!requireDiskAndMonitor || gpuIdle),
                Blocking = requireDiskAndMonitor,
                Detail = gpuOk
                    ? $"温度 {latestTelemetry.GpuTempC:F0}°C (<75°C)，功耗 {latestTelemetry.GpuPowerW:F2} W (<=45W)，占用 {latestTelemetry.GpuUtilPercent:F0}% (<=10%)，PCIe Replay={latestTelemetry.PcieReplayCount?.ToString() ?? "未知"}"
                    : "GPU 遥测不可用",
                Advice = gpuSafeLimits ? "" : "请等待目标 NVIDIA GPU 空闲或检查温度/功耗/PCIe Replay。"
            });

            // 4. Memory & commit thresholds (>=42 GiB phys, >=44 GiB commit for Guest/Firmware)
            var mem = ReadHostMemory();
            bool memOk = mem.availPhysGiB >= 42.0 && mem.availCommitGiB >= 44.0;
            report.Items.Add(new SecurityCheckItem
            {
                Name = "宿主内存安全门槛 (42 / 44 GiB)",
                Passed = memOk,
                Blocking = requireDiskAndMonitor,
                Detail = $"可用物理内存 {mem.availPhysGiB:F2} GiB / 可用提交内存 {mem.availCommitGiB:F2} GiB",
                Advice = memOk ? "" : "启动 32 GiB 虚拟机需至少保留 42 GiB 物理内存与 44 GiB 提交内存（管理器不自动关闭其他程序）。"
            });

            // 5. Independent Admin Monitor (Watch-NVIDIA.ps1 -> guard.alive, 15s tolerance + live PID check)
            bool monAlive = IsMonitorAlive(rt.TiWorkPath, out double age, out int monPid, out string monDetail);
            report.Items.Add(new SecurityCheckItem
            {
                Name = "独立管理员安全监控 (Watch-NVIDIA.ps1)",
                Passed = monAlive,
                Blocking = requireDiskAndMonitor,
                Detail = monDetail,
                Advice = monAlive ? "" : "点击「启动管理员监控」（标准 UAC 确认）；监控独立于管理器 GUI，防止界面崩溃导致保护失效。"
            });

            // 6. Manifest integrity
            report.Items.Add(new SecurityCheckItem
            {
                Name = "Core 清单完整性",
                Passed = rt.ManifestIntact,
                Blocking = true,
                Detail = rt.IntegritySummary,
                Advice = rt.ManifestIntact ? "" : "请核对 outputs\\SVMetal-076\\Ti\\manifest.txt 与文件完整性。"
            });

            // 7. Independent Guest Disk
            report.Items.Add(new SecurityCheckItem
            {
                Name = "独立可写虚拟磁盘 (macOS-Daily.qcow2)",
                Passed = rt.DiskReady,
                Blocking = false, // Blocking only for Guest launch, not Firmware
                Detail = rt.DiskReady ? $"已就绪：{rt.DiskPath}" : "尚未冷复制（支持无盘 Firmware；启动真实 macOS 前需在「磁盘管理」准备独立磁盘）",
                Advice = rt.DiskReady ? "" : "前往「磁盘管理」点击「准备独立虚拟磁盘」（绝不共享基线磁盘）。"
            });

            // 8. WATCHDOG dumps (read-only)
            try
            {
                string wdDir = @"C:\Windows\LiveKernelReports\WATCHDOG";
                if (Directory.Exists(wdDir))
                {
                    foreach (var f in new DirectoryInfo(wdDir).GetFiles("WATCHDOG-*.dmp").OrderByDescending(x => x.LastWriteTime).Take(10))
                        report.WatchdogDumps.Add($"{f.Name}  ({f.Length / 1024} KB, {f.LastWriteTime:yyyy-MM-dd HH:mm:ss})");
                }
            }
            catch { }

            // 9. Abnormal exit history from runs\*
            foreach (string runDir in adapter.ListRunDirs().Take(15))
            {
                string exitFile = Path.Combine(runDir, "exit.txt");
                string alertFile = Path.Combine(runDir, "ALERT");
                string name = Path.GetFileName(runDir);
                bool hasAlert = File.Exists(alertFile);
                string exitRaw = File.Exists(exitFile) ? File.ReadAllText(exitFile).Trim() : "";
                if (hasAlert || (!string.IsNullOrEmpty(exitRaw) && !exitRaw.StartsWith("0 ")))
                {
                    report.AbnormalExitHistory.Add($"{name}: exit={exitRaw}{(hasAlert ? " [ALERT]" : "")}");
                }
            }

            report.AllBlockingPassed = report.Items.Where(i => i.Blocking).All(i => i.Passed);
            return report;
        }
    }
}
