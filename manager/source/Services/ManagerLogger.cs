using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class ManagerLogger
    {
        private readonly string _logDir;
        private readonly object _sync = new object();
        private readonly long _maxBytes;
        private readonly int _maxArchives;
        private readonly List<LogEntry> _ring = new List<LogEntry>();
        private const int MaxRingEntries = 1000;

        // Scrub sensitive Bearer tokens, Apple SMC OSK (including multi-word OSK with spaces/parentheses), and GuestHub tokens
        private static readonly Regex RedactRegex = new Regex(
            @"(Bearer\s+[A-Za-z0-9_\-\.=]{8,}|HOST_DROP_TOKEN=[^\s]+|TRANSFER_TOKEN=[^\s]+|X-SVMetal-Token[:=]\s*[^\s]+|osk=[^,""\r\n]+?(?=(?:,|""|\s+-[a-z]|$)))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public event Action<LogEntry> EntryAdded;

        public ManagerLogger(string logDir, long maxBytes = 5 * 1024 * 1024, int maxArchives = 10)
        {
            _logDir = logDir;
            _maxBytes = maxBytes;
            _maxArchives = maxArchives;
            if (!Directory.Exists(_logDir)) Directory.CreateDirectory(_logDir);
        }

        public string CurrentLogPath => Path.Combine(_logDir, $"manager-{DateTime.Now:yyyyMMdd}.log");

        public static string Scrub(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return RedactRegex.Replace(text, "<REDACTED>");
        }

        public void Info(string source, string message) => Write("INFO", source, message);
        public void Warn(string source, string message) => Write("WARN", source, message);
        public void Error(string source, string message) => Write("ERROR", source, message);

        public void Write(string level, string source, string message)
        {
            string safe = Scrub(message);
            var entry = new LogEntry
            {
                Timestamp = DateTime.Now,
                Level = level,
                Source = source,
                Message = safe
            };
            string line = $"{entry.Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{entry.Level}] [{entry.Source}] {entry.Message}";
            lock (_sync)
            {
                _ring.Add(entry);
                if (_ring.Count > MaxRingEntries) _ring.RemoveAt(0);
                try
                {
                    RotateIfNeeded();
                    File.AppendAllText(CurrentLogPath, line + Environment.NewLine, new UTF8Encoding(false));
                }
                catch { /* Never crash app on log disk error */ }
            }
            EntryAdded?.Invoke(entry);
        }

        public List<LogEntry> GetRecentEntries()
        {
            lock (_sync) { return new List<LogEntry>(_ring); }
        }

        private void RotateIfNeeded()
        {
            string p = CurrentLogPath;
            if (File.Exists(p) && new FileInfo(p).Length >= _maxBytes)
            {
                string arch = Path.Combine(_logDir, $"manager-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                File.Move(p, arch);
                var files = new DirectoryInfo(_logDir).GetFiles("manager-*.log")
                    .OrderByDescending(f => f.LastWriteTimeUtc).Skip(_maxArchives).ToList();
                foreach (var f in files)
                {
                    try { f.Delete(); } catch { }
                }
            }
        }
    }
}
