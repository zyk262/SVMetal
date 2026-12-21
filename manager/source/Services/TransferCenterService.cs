using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class TransferCenterService : IDisposable
    {
        private readonly ManagerLogger _logger;
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        private Process _standaloneProc;
        private string _standaloneStopFile;
        private string _standaloneToken;
        private int _standalonePort;

        public TransferCenterService(ManagerLogger logger)
        {
            _logger = logger;
        }

        public bool IsStandaloneRunning => _standaloneProc != null && !_standaloneProc.HasExited;

        public async Task<(bool alive, List<TransferTaskModel> tasks)> PollTasksAsync(int port)
        {
            try
            {
                var resp = await _http.GetAsync($"http://127.0.0.1:{port}/api/tasks");
                if (!resp.IsSuccessStatusCode) return (false, new List<TransferTaskModel>());
                string body = await resp.Content.ReadAsStringAsync();
                var root = JsonHelper.ParseDict(body);
                var list = new List<TransferTaskModel>();
                if (root.TryGetValue("tasks", out object arrObj) && arrObj is IEnumerable arr)
                {
                    foreach (var item in arr)
                    {
                        if (item is Dictionary<string, object> raw)
                        {
                            var d = new Dictionary<string, object>(raw, StringComparer.OrdinalIgnoreCase);
                            list.Add(new TransferTaskModel
                            {
                                TaskId = JsonHelper.GetStr(d, "task_id"),
                                State = JsonHelper.GetStr(d, "state"),
                                TargetDir = JsonHelper.GetStr(d, "target_dir", "desktop"),
                                RootNames = JsonHelper.GetStrList(d, "root_names"),
                                TotalFiles = JsonHelper.GetInt(d, "total_files"),
                                FilesCompleted = JsonHelper.GetInt(d, "files_completed"),
                                TotalBytes = JsonHelper.GetLong(d, "total_bytes"),
                                BytesTransferred = JsonHelper.GetLong(d, "bytes_transferred"),
                                Percent = JsonHelper.GetDouble(d, "percent"),
                                CurrentFile = JsonHelper.GetStr(d, "current_file"),
                                SpeedBps = JsonHelper.GetDouble(d, "speed_bps"),
                                EtaSeconds = JsonHelper.GetNullableDouble(d, "eta_seconds"),
                                SavedPaths = JsonHelper.GetStrList(d, "saved_paths"),
                                DestinationDir = JsonHelper.GetStr(d, "destination_dir"),
                                ErrorCode = JsonHelper.GetStr(d, "error_code"),
                                ErrorMessage = JsonHelper.GetStr(d, "error_message")
                            });
                        }
                    }
                }
                return (true, list);
            }
            catch
            {
                return (false, new List<TransferTaskModel>());
            }
        }

        public async Task<bool> CancelTaskAsync(int port, string taskId)
        {
            try
            {
                var resp = await _http.PostAsync($"http://127.0.0.1:{port}/api/tasks/{taskId}/cancel",
                    new StringContent("{}", Encoding.UTF8, "application/json"));
                _logger.Info("Transfer", $"取消任务 {taskId}: HTTP {(int)resp.StatusCode}");
                return resp.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        public async Task<bool> RetryTaskAsync(int port, string taskId)
        {
            try
            {
                var resp = await _http.PostAsync($"http://127.0.0.1:{port}/api/tasks/{taskId}/retry",
                    new StringContent("{}", Encoding.UTF8, "application/json"));
                _logger.Info("Transfer", $"重试任务 {taskId}: HTTP {(int)resp.StatusCode}");
                return resp.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        /// <summary>
        /// Starts a Manager-owned local SVTransfer instance when no VM-owned instance is running (e.g. for host-side testing).
        /// </summary>
        public (bool ok, string message) StartStandaloneService(ICoreAdapter adapter)
        {
            var prof = adapter.ReadProfile();
            if (TelemetryService.IsTcpPortListening(prof.DropPort))
                return (true, $"SVTransfer 已在 127.0.0.1:{prof.DropPort} 运行。");

            string script = Path.Combine(adapter.Runtime.RootPath, @"transfer\svtransfer_host.py");
            if (!File.Exists(script))
                return (false, $"当前版本 ({adapter.Runtime.Manifest.Id}) 不含 svtransfer_host.py。");

            string py = Environment.GetEnvironmentVariable("SVMETAL_PYTHON");
            if (string.IsNullOrWhiteSpace(py) || !File.Exists(py)) py = "python.exe";

            byte[] rnd = new byte[24];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(rnd);
            _standaloneToken = Convert.ToBase64String(rnd).Replace('+', '-').Replace('/', '_').TrimEnd('=');
            _standalonePort = prof.DropPort;
            _standaloneStopFile = Path.Combine(Path.GetTempPath(), $"svmgr-transfer-{Guid.NewGuid():N}.stop");

            string extraArgs = "";
            try
            {
                string srcText = File.ReadAllText(script, Encoding.UTF8);
                if (srcText.Contains("--parent-pid"))
                    extraArgs = $" --parent-pid {Process.GetCurrentProcess().Id} --session-id manager-standalone";
            }
            catch { }

            var psi = new ProcessStartInfo(py, $"-I -u \"{script}\" --host 127.0.0.1 --port {prof.DropPort} --target {prof.DropTarget} --stop-file \"{_standaloneStopFile}\"{extraArgs}")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.EnvironmentVariables["SV0791_TRANSFER_TOKEN"] = _standaloneToken;
            _standaloneProc = Process.Start(psi);
            _logger.Info("Transfer", $"已启动独立 SVTransfer 本地测试服务 (PID {_standaloneProc.Id}, 127.0.0.1:{prof.DropPort})");
            return (true, $"已启动本地 SVTransfer 服务 (127.0.0.1:{prof.DropPort})。");
        }

        public void StopStandaloneService()
        {
            if (_standaloneProc == null) return;
            try
            {
                if (!string.IsNullOrEmpty(_standaloneStopFile)) File.WriteAllText(_standaloneStopFile, "stop");
                if (!_standaloneProc.WaitForExit(2500)) _standaloneProc.Kill();
            }
            catch { }
            finally
            {
                try { if (!string.IsNullOrEmpty(_standaloneStopFile) && File.Exists(_standaloneStopFile)) File.Delete(_standaloneStopFile); } catch { }
                _standaloneProc?.Dispose();
                _standaloneProc = null;
                _standaloneToken = null;
            }
        }

        /// <summary>
        /// Sends files/folders dropped onto the Manager window (or chosen via dialog).
        /// - If Manager owns the standalone SVTransfer token, posts directly with Bearer auth.
        /// - If QEMU/Reims owns SVTransfer, delegates cleanly via QEMU's Win32 SDL3 window (or informs user).
        /// </summary>
        public async Task<(bool ok, string message)> SendPathsAsync(ICoreAdapter adapter, string[] paths)
        {
            if (paths == null || paths.Length == 0) return (false, "未选择任何文件或文件夹。");
            var prof = adapter.ReadProfile();

            if (IsStandaloneRunning && !string.IsNullOrEmpty(_standaloneToken))
            {
                var payload = new Dictionary<string, object>
                {
                    ["display_index"] = 0,
                    ["norm_x"] = 0.5,
                    ["norm_y"] = 0.5,
                    ["in_image"] = true,
                    ["paths"] = paths.ToList()
                };
                var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_standalonePort}/host-drop")
                {
                    Content = new StringContent(JsonHelper.SerializePretty(payload), Encoding.UTF8, "application/json")
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _standaloneToken);
                var resp = await _http.SendAsync(req);
                if (resp.IsSuccessStatusCode)
                {
                    _logger.Info("Transfer", $"已提交 {paths.Length} 项至 SVTransfer (HTTP {(int)resp.StatusCode})");
                    return (true, $"已提交 {paths.Length} 项至 SVTransfer 传输队列。");
                }
                return (false, $"SVTransfer 返回 HTTP {(int)resp.StatusCode}");
            }

            if (TelemetryService.IsTcpPortListening(prof.DropPort))
            {
                return (false, "当前 SVTransfer 由运行中的虚拟机会话独占 Bearer 令牌保护（防越权）；请直接将文件拖入虚拟机窗口，或先停止虚拟机后使用独立本地服务测试。");
            }

            return (false, "SVTransfer 服务未运行。请先在配置中启用「文件拖拽」并启动虚拟机，或点击「启动本地测试服务」。");
        }

        public void Dispose()
        {
            StopStandaloneService();
            _http?.Dispose();
        }
    }
}
