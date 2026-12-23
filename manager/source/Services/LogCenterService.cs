using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class LogCenterService
    {
        private readonly ManagerLogger _logger;
        private readonly string _managerLogDir;

        public static readonly string[] AllSources =
        {
            "全部", "Manager", "QEMU", "Reims", "Vulkan", "安全监控",
            "全局代理", "剪贴板", "文件传输", "WebDAV", "MIDI", "音频", "WATCHDOG"
        };

        public LogCenterService(ManagerLogger logger, string managerLogDir)
        {
            _logger = logger;
            _managerLogDir = managerLogDir;
        }

        public List<LogEntry> CollectLogsForRun(ICoreAdapter adapter, string runDir = null, int maxLinesPerFile = 250)
        {
            var list = new List<LogEntry>();
            list.AddRange(_logger.GetRecentEntries());

            var rt = adapter.Runtime;
            if (!rt.IsInstalled) return list;

            string targetRun = string.IsNullOrEmpty(runDir) ? adapter.GetLatestRunDir() : runDir;
            if (!string.IsNullOrEmpty(targetRun) && Directory.Exists(targetRun))
            {
                ReadTailEntries(Path.Combine(targetRun, "qemu.log"), "QEMU", list, maxLinesPerFile);
                ReadTailEntries(Path.Combine(targetRun, "timeline.txt"), "Reims", list, maxLinesPerFile);
                ReadTailEntries(Path.Combine(targetRun, "qmp.log"), "QEMU", list, 80);
                ReadTailEntries(Path.Combine(targetRun, "netproxy.log"), "全局代理", list, 120);
                ReadTailEntries(Path.Combine(targetRun, "clipboard.log"), "剪贴板", list, 120);
                ReadTailEntries(Path.Combine(targetRun, "transfer.log"), "文件传输", list, 120);
                ReadTailEntries(Path.Combine(targetRun, "share.log"), "WebDAV", list, 120);
                ReadTailEntries(Path.Combine(targetRun, "midi.log"), "MIDI", list, 120);
                ReadTailEntries(Path.Combine(targetRun, "enum.log"), "Vulkan", list, 100);
                ReadTailEntries(Path.Combine(targetRun, "events.log"), "WATCHDOG", list, 100);
                ReadTailEntries(Path.Combine(targetRun, "events.txt"), "WATCHDOG", list, 100);
            }

            // Latest guard CSV summary line
            string guardCsv = adapter.GetLatestGuardCsv();
            if (!string.IsNullOrEmpty(guardCsv) && File.Exists(guardCsv))
            {
                ReadTailEntries(guardCsv, "安全监控", list, 30);
            }

            // Latest WATCHDOG dump records (read-only metadata, never binary dump!)
            try
            {
                string wdDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"LiveKernelReports\WATCHDOG");
                if (Directory.Exists(wdDir))
                {
                    foreach (var f in new DirectoryInfo(wdDir).GetFiles("WATCHDOG-*.dmp").OrderByDescending(x => x.LastWriteTime).Take(5))
                    {
                        list.Add(new LogEntry
                        {
                            Timestamp = f.LastWriteTime,
                            Level = "WARN",
                            Source = "WATCHDOG",
                            Message = $"系统转储记录: {f.Name} ({f.Length / 1024} KB)"
                        });
                    }
                }
            }
            catch { }

            return list.OrderByDescending(e => e.Timestamp).Take(1500).ToList();
        }

        private static void ReadTailEntries(string path, string defaultSource, List<LogEntry> target, int maxLines)
        {
            if (!File.Exists(path)) return;
            try
            {
                var lines = new List<string>();
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    if (fs.Length > 256 * 1024) fs.Seek(-256 * 1024, SeekOrigin.End);
                    string line;
                    while ((line = sr.ReadLine()) != null)
                        if (!string.IsNullOrWhiteSpace(line)) lines.Add(line);
                }
                int start = Math.Max(0, lines.Count - maxLines);
                DateTime fallbackTime = File.GetLastWriteTime(path);
                for (int i = start; i < lines.Count; i++)
                {
                    string raw = ManagerLogger.Scrub(lines[i]);
                    string src = ClassifySource(defaultSource, raw);
                    string lvl = ClassifyLevel(raw);
                    DateTime ts = TryParseTimestamp(raw, fallbackTime);
                    target.Add(new LogEntry { Timestamp = ts, Level = lvl, Source = src, Message = raw });
                }
            }
            catch { }
        }

        private static string ClassifySource(string def, string line)
        {
            if (def == "QEMU")
            {
                if (line.IndexOf("vulkan", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("nvoglv64", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("VK_", StringComparison.OrdinalIgnoreCase) >= 0) return "Vulkan";
                if (line.IndexOf("SV073", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("SV076", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("reims", StringComparison.OrdinalIgnoreCase) >= 0) return "Reims";
                if (line.IndexOf("dsound", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    line.IndexOf("virtio-sound", StringComparison.OrdinalIgnoreCase) >= 0) return "音频";
            }
            return def;
        }

        private static string ClassifyLevel(string line)
        {
            if (Regex.IsMatch(line, @"\b(ERROR|FAILED|STOP|DEVICE[_ ]LOST|ALERT|panicked|REJECT)\b", RegexOptions.IgnoreCase))
                return "ERROR";
            if (Regex.IsMatch(line, @"\b(WARN|WARNING|timeout|missing|retry)\b", RegexOptions.IgnoreCase))
                return "WARN";
            return "INFO";
        }

        private static DateTime TryParseTimestamp(string line, DateTime fallback)
        {
            var m = Regex.Match(line, @"(\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2})");
            if (m.Success && DateTime.TryParse(m.Groups[1].Value, out DateTime dt)) return dt;
            return fallback;
        }

        public void ExportFilteredLogs(string outputPath, IEnumerable<LogEntry> entries)
        {
            var sb = new StringBuilder();
            foreach (var e in entries)
                sb.AppendLine($"{e.Timestamp:yyyy-MM-dd HH:mm:ss} [{e.Level}] [{e.Source}] {ManagerLogger.Scrub(e.Message)}");
            File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
            _logger.Info("LogCenter", $"已导出筛选日志至 {outputPath}");
        }

        /// <summary>
        /// Builds a privacy-scrubbed diagnostic ZIP bundle (NEVER includes qcow2 disks, dumps, tokens, or clipboard text).
        /// </summary>
        public string CreateDiagnosticBundle(ICoreAdapter adapter, SecurityCheckReport sec, NetworkDiagnosticReport net, string outDir)
        {
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
            string zipPath = Path.Combine(outDir, $"SVMetal-Diag-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            string tmpDir = Path.Combine(Path.GetTempPath(), "svmetal-diag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                // 1. Summary JSON
                JsonHelper.WriteJsonFile(Path.Combine(tmpDir, "diagnostic-summary.json"), new Dictionary<string, object>
                {
                    ["generatedAt"] = DateTime.Now.ToString("o"),
                    ["coreId"] = adapter.Runtime.Manifest.Id,
                    ["coreRoot"] = adapter.Runtime.RootPath,
                    ["diskReady"] = adapter.Runtime.DiskReady,
                    ["hasStopLock"] = adapter.Runtime.HasStopLock,
                    ["securityAllBlockingPassed"] = sec?.AllBlockingPassed ?? false,
                    ["watchdogCount"] = sec?.WatchdogDumps?.Count ?? 0,
                    ["networkEnabled"] = net?.NetworkEnabled ?? false,
                    ["proxyReachable"] = net?.ProxyReachable ?? false
                });

                // 2. Scrubbed profile.json & latest run text logs
                string profPath = Path.Combine(adapter.Runtime.TiOutputPath, "profile.json");
                if (File.Exists(profPath)) CopyScrubbedText(profPath, Path.Combine(tmpDir, "profile.json"));

                string latest = adapter.GetLatestRunDir();
                if (!string.IsNullOrEmpty(latest) && Directory.Exists(latest))
                {
                    string runOut = Path.Combine(tmpDir, "latest-run");
                    Directory.CreateDirectory(runOut);
                    foreach (string name in new[] { "session-summary.json", "env.txt", "exit.txt", "timeline.txt", "qemu.log", "qmp-devices.json", "transfer.log", "share.log", "midi.log", "clipboard.log" })
                    {
                        string src = Path.Combine(latest, name);
                        if (File.Exists(src) && new FileInfo(src).Length < 4 * 1024 * 1024)
                            CopyScrubbedText(src, Path.Combine(runOut, name));
                    }
                }

                // 3. Manager log
                if (File.Exists(_logger.CurrentLogPath))
                    CopyScrubbedText(_logger.CurrentLogPath, Path.Combine(tmpDir, "manager.log"));

                // 4. Latest guard CSV
                string guard = adapter.GetLatestGuardCsv();
                if (!string.IsNullOrEmpty(guard) && File.Exists(guard))
                    CopyScrubbedText(guard, Path.Combine(tmpDir, Path.GetFileName(guard)));

                if (File.Exists(zipPath)) File.Delete(zipPath);
                ZipFile.CreateFromDirectory(tmpDir, zipPath, CompressionLevel.Optimal, false);
                _logger.Info("LogCenter", $"已生成脱敏诊断包: {zipPath}");
                return zipPath;
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void CopyScrubbedText(string src, string dst)
        {
            string raw = VmIdentityService.ReadAllTextShared(src);
            File.WriteAllText(dst, ManagerLogger.Scrub(raw), new UTF8Encoding(false));
        }
    }
}
