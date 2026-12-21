using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SVMetalManager.Services
{
    public class ActiveVmSession
    {
        public string SessionId { get; set; } = "";
        public string CoreId { get; set; } = "";
        public string Mode { get; set; } = "";
        public int QemuPid { get; set; }
        public long QemuStartFileTime { get; set; }
        public int WatcherPid { get; set; }
        public long WatcherStartFileTime { get; set; }
        public int QmpPort { get; set; }
        public string DiskPath { get; set; } = "";
        public string RunDir { get; set; } = "";
    }

    /// <summary>
    /// Verifies SVMetal-owned process identities (PID + Win32 kernel creation FILETIME + process name)
    /// and Check/Firmware JSON fingerprints so unrelated third-party QEMU processes or reused PIDs
    /// are NEVER misidentified, hijacked, or shut down.
    /// </summary>
    public static class VmIdentityService
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(
            IntPtr hProcess,
            out FILETIME lpCreationTime,
            out FILETIME lpExitTime,
            out FILETIME lpKernelTime,
            out FILETIME lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint STILL_ACTIVE = 259;

        public static string ReadAllTextShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                return sr.ReadToEnd();
            }
        }

        public static long GetProcessStartFileTimeUtc(int pid)
        {
            if (pid <= 0) return 0;
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return 0;
            try
            {
                if (!GetExitCodeProcess(h, out uint code) || code != STILL_ACTIVE) return 0;
                if (!GetProcessTimes(h, out FILETIME ct, out _, out _, out _)) return 0;
                return (long)(((ulong)ct.dwHighDateTime << 32) | ct.dwLowDateTime);
            }
            finally
            {
                CloseHandle(h);
            }
        }

        /// <summary>
        /// Verifies PID is alive and (when expectedStartFileTime > 0) matches the kernel creation timestamp
        /// within 10ms (100,000 FILETIME ticks) to prevent OS PID reuse false positives.
        /// </summary>
        public static bool IsProcessAliveWithStartTime(int pid, long expectedStartFileTime = 0)
        {
            if (pid <= 0) return false;
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                // ERROR_ACCESS_DENIED (5): elevated process exists; only trust if we have no disproving timestamp
                return err == 5 && expectedStartFileTime <= 0;
            }
            try
            {
                if (!GetExitCodeProcess(h, out uint code) || code != STILL_ACTIVE) return false;
                if (expectedStartFileTime > 0 && GetProcessTimes(h, out FILETIME ct, out _, out _, out _))
                {
                    long actual = (long)(((ulong)ct.dwHighDateTime << 32) | ct.dwLowDateTime);
                    if (Math.Abs(actual - expectedStartFileTime) > 100000L) return false;
                }
                return true;
            }
            finally
            {
                CloseHandle(h);
            }
        }

        public static bool TryGetActiveSession(string tiWorkPath, out ActiveVmSession session)
        {
            session = null;
            if (string.IsNullOrWhiteSpace(tiWorkPath)) return false;
            string sessPath = Path.Combine(tiWorkPath, "active-session.json");
            if (!File.Exists(sessPath)) return false;

            try
            {
                string raw = ReadAllTextShared(sessPath);
                var d = JsonHelper.ParseDict(raw);
                int qpid = JsonHelper.GetInt(d, "qemu_pid", 0);
                long qft = JsonHelper.GetLong(d, "qemu_start_filetime", 0);
                if (qpid <= 0) return false;
                if (!IsProcessAliveWithStartTime(qpid, qft)) return false;

                // Double-check process name matches QEMU to guard against non-QEMU PID collision
                try
                {
                    using (var p = Process.GetProcessById(qpid))
                    {
                        if (!p.ProcessName.StartsWith("qemu-system-", StringComparison.OrdinalIgnoreCase))
                            return false;
                    }
                }
                catch
                {
                    return false;
                }

                session = new ActiveVmSession
                {
                    SessionId = JsonHelper.GetStr(d, "session_id", ""),
                    CoreId = JsonHelper.GetStr(d, "core_id", ""),
                    Mode = JsonHelper.GetStr(d, "mode", ""),
                    QemuPid = qpid,
                    QemuStartFileTime = qft,
                    WatcherPid = JsonHelper.GetInt(d, "watcher_pid", 0),
                    WatcherStartFileTime = JsonHelper.GetLong(d, "watcher_start_filetime", 0),
                    QmpPort = JsonHelper.GetInt(d, "qmp_port", 0),
                    DiskPath = JsonHelper.GetStr(d, "disk_path", ""),
                    RunDir = JsonHelper.GetStr(d, "run_dir", "")
                };
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsDiskLockActivelyHeld(string diskPath, out string holderDetail)
        {
            holderDetail = "";
            if (string.IsNullOrWhiteSpace(diskPath)) return false;
            string lockPath = diskPath + ".svmetal.lock";
            if (!File.Exists(lockPath)) return false;

            try
            {
                var d = JsonHelper.ParseDict(ReadAllTextShared(lockPath));
                int pid = JsonHelper.GetInt(d, "pid", 0);
                long ft = JsonHelper.GetLong(d, "start_filetime", 0);
                int wpid = JsonHelper.GetInt(d, "watcher_pid", 0);
                long wft = JsonHelper.GetLong(d, "watcher_start_filetime", 0);
                string sid = JsonHelper.GetStr(d, "session_id", "unknown");

                if (pid > 0 && IsProcessAliveWithStartTime(pid, ft))
                {
                    holderDetail = $"session={sid} PID={pid}";
                    return true;
                }
                if (wpid > 0 && IsProcessAliveWithStartTime(wpid, wft))
                {
                    holderDetail = $"session={sid} watcherPID={wpid}";
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static string Sha256File(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return "";
            try
            {
                using (var sha = SHA256.Create())
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                }
            }
            catch { return ""; }
        }

        /// <summary>
        /// Validates passed-Check.txt or passed-A-*.txt JSON fingerprint against current GPU UUID,
        /// profile.json, manifest.txt, and reims_vgpu_c.dll so stale markers auto-invalidate after changes.
        /// </summary>
        public static bool ValidatePassMarker(string tiWorkPath, string tiOutputPath, string markerFileName, string expectedGpuUuid, out string reason)
        {
            reason = "";
            string markerPath = Path.Combine(tiWorkPath, markerFileName);
            if (!File.Exists(markerPath))
            {
                reason = $"缺少验证标记 {markerFileName}";
                return false;
            }
            try
            {
                var d = JsonHelper.ParseDict(ReadAllTextShared(markerPath));
                if (JsonHelper.GetInt(d, "schema", 0) != 2)
                {
                    reason = $"{markerFileName} 为旧版无指纹格式，需重新验证";
                    return false;
                }
                string savedUuid = JsonHelper.GetStr(d, "gpu_uuid", "");
                if (!string.IsNullOrEmpty(expectedGpuUuid) &&
                    !string.Equals(savedUuid, expectedGpuUuid.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    reason = $"目标 GPU UUID 已变更 ({savedUuid} -> {expectedGpuUuid})";
                    return false;
                }
                string profSha = Sha256File(Path.Combine(tiOutputPath, "profile.json"));
                string savedProfSha = JsonHelper.GetStr(d, "profile_sha256", "");
                if (!string.IsNullOrEmpty(profSha) && !string.Equals(savedProfSha, profSha, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "profile.json 配置已修改";
                    return false;
                }
                string manPath = Path.Combine(tiOutputPath, "manifest.txt");
                if (File.Exists(manPath))
                {
                    string manSha = Sha256File(manPath);
                    string savedManSha = JsonHelper.GetStr(d, "manifest_sha256", "");
                    if (!string.Equals(savedManSha, manSha, StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "Core 脚本清单 manifest.txt 已变更";
                        return false;
                    }
                }
                string dllPath = Path.Combine(tiWorkPath, @"qemu\bin\reims_vgpu_c.dll");
                if (!File.Exists(dllPath)) dllPath = Path.Combine(tiWorkPath, @"fixed\qemu\bin\reims_vgpu_c.dll");
                if (File.Exists(dllPath))
                {
                    string dllSha = Sha256File(dllPath);
                    string savedDllSha = JsonHelper.GetStr(d, "reims_dll_sha256", "");
                    if (!string.Equals(savedDllSha, dllSha, StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "reims_vgpu_c.dll 二进制已更新";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                reason = $"解析 {markerFileName} 失败: {ex.Message}";
                return false;
            }
        }
    }
}
