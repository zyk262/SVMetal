using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    /// <summary>
    /// Built-in loopback-only (127.0.0.1) unified macOS guest enhancement hub for SVMetal Manager v0.2.0.
    /// - Token-authenticated (X-SVMetal-Token, 256-bit random hex, never logged in plaintext).
    /// - Strictly whitelisted command operations (NO arbitrary remote shell execution).
    /// - Read-only local proxy local proxy auto-detection (never alters Windows global proxy, firewall, or local proxy).
    /// - SHA-256 verified guest bundle distribution for one-click update & rollback.
    /// </summary>
    public class GuestHubService : IDisposable
    {
        private static readonly HashSet<string> AllowedOps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sync_config", "service_action", "update_bundle", "collect_telemetry", "ping"
        };

        private static readonly HashSet<string> AllowedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "svclip", "svdrop", "svproxy", "svshare", "svmidi", "svtelemetry"
        };

        private static readonly HashSet<string> AllowedActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "start", "stop", "restart", "repair", "status"
        };

        private static readonly Dictionary<string, string> ComponentLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["svclip"]      = "双向剪贴板 (SVClip)",
            ["svdrop"]      = "文件拖拽接收 (SVDrop)",
            ["svproxy"]     = "网络代理自动同步 (SVProxy)",
            ["svshare"]     = "共享文件夹 (SVShare · 按需)",
            ["svmidi"]      = "CoreMIDI 桥接 (SVMIDI · 按需)",
            ["svtelemetry"] = "客体实时遥测 (SVTelemetry)"
        };

        private readonly string _managerRoot;
        private readonly ManagerConfig _cfg;
        private readonly ManagerLogger _logger;
        private readonly Func<ICoreAdapter> _adapterGetter;
        private readonly object _sync = new object();

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private Timer _proxyTimer;
        private string _token = "";
        private string _tokenPath = "";

        private readonly Queue<Dictionary<string, object>> _pendingCommands = new Queue<Dictionary<string, object>>();
        private readonly List<GuestCommandRecord> _commandHistory = new List<GuestCommandRecord>();
        private readonly Dictionary<string, string> _componentLastErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool IsRunning { get; private set; }
        public int ListeningPort { get; private set; }
        public string LastListenError { get; private set; } = "";
        public bool V2rayProcessDetected { get; private set; }
        public bool ProxyReachable { get; private set; }
        public int DetectedProxyPort { get; private set; }
        public string ProxyDetectNote { get; private set; } = "尚未检测";
        public GuestTelemetrySnapshot LatestTelemetry { get; private set; } = new GuestTelemetrySnapshot();

        public bool IsGuestConnected
        {
            get
            {
                lock (_sync)
                {
                    return LatestTelemetry.Connected &&
                           (DateTime.Now - LatestTelemetry.LastHeartbeat).TotalSeconds <= 15.0;
                }
            }
        }

        public event Action GuestStateChanged;

        public GuestHubService(string managerRoot, ManagerConfig cfg, ManagerLogger logger, Func<ICoreAdapter> adapterGetter)
        {
            _managerRoot = managerRoot;
            _cfg = cfg;
            _logger = logger;
            _adapterGetter = adapterGetter;
            _tokenPath = Path.Combine(_managerRoot, @"configs\guest-hub.token");
            _token = LoadOrCreateToken(_tokenPath);
            DetectedProxyPort = _cfg.ProxyPort;
        }

        public string GetTokenForLocalTest() => _token;

        private static string LoadOrCreateToken(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    string existing = File.ReadAllText(path, Encoding.ASCII).Trim();
                    if (existing.Length >= 32 && Regex.IsMatch(existing, "^[0-9a-fA-F]+$"))
                        return existing;
                }
                byte[] buf = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(buf);
                string hex = BitConverter.ToString(buf).Replace("-", "").ToLowerInvariant();
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, hex + "\n", Encoding.ASCII);
                return hex;
            }
            catch
            {
                return Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            }
        }

        public bool Start(int? overridePort = null)
        {
            if (IsRunning) return true;
            int port = overridePort ?? (_cfg.GuestHubPort >= 1024 && _cfg.GuestHubPort <= 65535 ? _cfg.GuestHubPort : 18095);
            try
            {
                _cts = new CancellationTokenSource();
                _listener = new HttpListener();
                // STRICTLY 127.0.0.1 loopback only — NEVER bind 0.0.0.0 or expose outside host!
                _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                _listener.Start();
                ListeningPort = port;
                IsRunning = true;
                LastListenError = "";
                _logger.Info("GuestHub", $"统一客体管理中心已启动（仅限本地环回 http://127.0.0.1:{port}/，令牌鉴权 + 命令白名单）");
                Task.Run(() => AcceptLoopAsync(_cts.Token));

                // Read-only local proxy proxy probe every 5 seconds
                ProbeLocalProxyOnce();
                _proxyTimer = new Timer(_ => ProbeLocalProxyOnce(), null, 5000, 5000);
                return true;
            }
            catch (Exception ex)
            {
                IsRunning = false;
                LastListenError = ex.Message;
                _logger.Warn("GuestHub", $"监听 127.0.0.1:{port} 失败（可能端口已被另一实例占用）: {ex.Message}");
                return false;
            }
        }

        public void Stop()
        {
            try { _proxyTimer?.Dispose(); _proxyTimer = null; } catch { }
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); _listener?.Close(); } catch { }
            _listener = null;
            IsRunning = false;
        }

        public void ProbeLocalProxyOnce()
        {
            try
            {
                bool v2rayAlive = false;
                try
                {
                    v2rayAlive = false ||
                                 Process.GetProcessesByName("xray").Length > 0 ||
                                 Process.GetProcessesByName("sing-box").Length > 0;
                }
                catch { }

                int effectivePort = _cfg.ProxyPort;
                bool reachable = TestLoopbackTcp(_cfg.ProxyHost, _cfg.ProxyPort);

                if (!reachable && _cfg.ProxyAutoDetect)
                {
                    int[] candidates = { 7890, 7897, 8080, 1080 };
                    foreach (int p in candidates)
                    {
                        if (p == _cfg.ProxyPort) continue;
                        if (TestLoopbackTcp("127.0.0.1", p))
                        {
                            effectivePort = p;
                            reachable = true;
                            break;
                        }
                    }
                }

                bool changed = (DetectedProxyPort != effectivePort) || (ProxyReachable != reachable) || (V2rayProcessDetected != v2rayAlive);
                V2rayProcessDetected = v2rayAlive;
                ProxyReachable = reachable;
                DetectedProxyPort = effectivePort;
                ProxyDetectNote = reachable
                    ? $"{(v2rayAlive ? "本地代理服务运行中" : "检测到本地代理端口")} · 127.0.0.1:{effectivePort} 可达（客体通过 10.0.2.2:{effectivePort} 访问）"
                    : $"{(v2rayAlive ? "检测到本地代理但端口未通" : "未检测到活跃本地代理")} (目标 {_cfg.ProxyHost}:{_cfg.ProxyPort})";

                if (changed) GuestStateChanged?.Invoke();
            }
            catch { }
        }

        private static bool TestLoopbackTcp(string host, int port)
        {
            if (port <= 0 || port > 65535) return false;
            string target = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host;
            try
            {
                using (var cli = new TcpClient())
                {
                    var ar = cli.BeginConnect(target, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(220)) return false;
                    cli.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        public Dictionary<string, object> BuildDesiredConfig()
        {
            int effectivePort = (_cfg.ProxyAutoDetect && ProxyReachable) ? DetectedProxyPort : _cfg.ProxyPort;
            // When Core v0.8.3+ Global Transparent Proxy is enabled, do NOT push macOS manual HTTP System Proxy!
            bool transparentProxyActive = false;
            try
            {
                var ad = _adapterGetter?.Invoke();
                if (ad != null && ad.Runtime.Manifest.Capabilities.GlobalProxy)
                {
                    var prof = ad.ReadProfile();
                    transparentProxyActive = prof.Network && prof.GlobalProxy;
                }
            }
            catch { }
            return new Dictionary<string, object>
            {
                ["clipboard"]     = _cfg.GuestWantClipboard,
                ["drag_drop"]     = _cfg.GuestWantDragDrop,
                ["proxy_enabled"] = !transparentProxyActive && _cfg.GuestWantProxy && ProxyReachable,
                ["proxy_host"]    = "10.0.2.2",
                ["proxy_port"]    = effectivePort,
                ["file_share"]    = _cfg.GuestWantFileShare,
                ["midi"]          = _cfg.GuestWantMidi,
                ["telemetry"]     = _cfg.GuestWantTelemetry
            };
        }

        public string ComputeDesiredConfigHash(Dictionary<string, object> desired)
        {
            string raw = JsonHelper.SerializePretty(desired);
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant().Substring(0, 16);
            }
        }

        public (bool ok, string message) EnqueueWhitelistedCommand(string op, string component = "", string action = "")
        {
            if (!AllowedOps.Contains(op ?? ""))
                return (false, $"命令 '{op}' 不在安全白名单内，已拒绝。");

            if (string.Equals(op, "service_action", StringComparison.OrdinalIgnoreCase))
            {
                if (!AllowedComponents.Contains(component ?? ""))
                    return (false, $"未知组件 '{component}'，已拒绝。");
                if (!AllowedActions.Contains(action ?? ""))
                    return (false, $"操作 '{action}' 不在白名单内，已拒绝。");
            }

            string id = "cmd-" + DateTime.Now.ToString("HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var payload = new Dictionary<string, object>
            {
                ["id"] = id,
                ["op"] = op
            };
            if (!string.IsNullOrEmpty(component)) payload["component"] = component;
            if (!string.IsNullOrEmpty(action)) payload["action"] = action;
            if (string.Equals(component, "svproxy", StringComparison.OrdinalIgnoreCase))
            {
                payload["proxy_host"] = "10.0.2.2";
                payload["proxy_port"] = (_cfg.ProxyAutoDetect && ProxyReachable) ? DetectedProxyPort : _cfg.ProxyPort;
            }
            if (string.Equals(op, "sync_config", StringComparison.OrdinalIgnoreCase))
            {
                payload["config"] = BuildDesiredConfig();
            }

            lock (_sync)
            {
                _pendingCommands.Enqueue(payload);
                _commandHistory.Insert(0, new GuestCommandRecord
                {
                    Id = id,
                    EnqueuedAt = DateTime.Now,
                    Op = op,
                    Component = component,
                    Action = action,
                    Completed = false,
                    Ok = false,
                    Message = "已入队，等待客体代理心跳拉取..."
                });
                if (_commandHistory.Count > 50) _commandHistory.RemoveAt(_commandHistory.Count - 1);
            }

            _logger.Info("GuestHub", $"已下发白名单命令 id={id} op={op} comp={component} action={action}");
            GuestStateChanged?.Invoke();
            return (true, $"已下发命令 {op} ({component} {action})，等待客体代理响应。");
        }

        public List<GuestCommandRecord> GetCommandHistory()
        {
            lock (_sync) { return new List<GuestCommandRecord>(_commandHistory); }
        }

        public GuestTelemetrySnapshot GetSnapshotCopy()
        {
            lock (_sync)
            {
                bool alive = LatestTelemetry.Connected &&
                             (DateTime.Now - LatestTelemetry.LastHeartbeat).TotalSeconds <= 15.0;

                var snap = new GuestTelemetrySnapshot
                {
                    Connected = alive,
                    LastHeartbeat = LatestTelemetry.LastHeartbeat,
                    AgentVersion = alive ? LatestTelemetry.AgentVersion : "N/A",
                    MacosVersion = alive ? LatestTelemetry.MacosVersion : "N/A",
                    DisplayRes = alive ? LatestTelemetry.DisplayRes : "N/A",
                    DisplayHz = alive ? LatestTelemetry.DisplayHz : "N/A",
                    AudioDevice = alive ? LatestTelemetry.AudioDevice : "N/A",
                    AudioSampleRate = alive ? LatestTelemetry.AudioSampleRate : "N/A",
                    CpuPercent = alive ? LatestTelemetry.CpuPercent : null,
                    MemUsedGiB = alive ? LatestTelemetry.MemUsedGiB : null,
                    MemTotalGiB = alive ? LatestTelemetry.MemTotalGiB : null,
                    DiskUsedGiB = alive ? LatestTelemetry.DiskUsedGiB : null,
                    DiskTotalGiB = alive ? LatestTelemetry.DiskTotalGiB : null,
                    NetRxKBps = alive ? LatestTelemetry.NetRxKBps : null,
                    NetTxKBps = alive ? LatestTelemetry.NetTxKBps : null,
                    UptimeSeconds = alive ? LatestTelemetry.UptimeSeconds : null
                };

                foreach (var kv in ComponentLabels)
                {
                    bool want = GetConfiguredWant(kv.Key);
                    GuestComponentStatus existing = null;
                    if (alive) LatestTelemetry.Components.TryGetValue(kv.Key, out existing);
                    _componentLastErrors.TryGetValue(kv.Key, out string lastErr);

                    snap.Components[kv.Key] = new GuestComponentStatus
                    {
                        Id = kv.Key,
                        DisplayName = kv.Value,
                        ConfiguredEnabled = want,
                        Installed = alive && existing != null && existing.Installed,
                        Running = alive && existing != null && existing.Running,
                        Connected = alive && existing != null && existing.Connected,
                        Version = (alive && existing != null) ? existing.Version : "N/A",
                        State = alive ? (existing?.State ?? "未知") : "代理未连接",
                        Pid = (alive && existing != null) ? existing.Pid : 0,
                        LastError = string.IsNullOrEmpty(lastErr) ? "无" : lastErr
                    };
                }
                return snap;
            }
        }

        private bool GetConfiguredWant(string comp)
        {
            switch (comp.ToLowerInvariant())
            {
                case "svclip": return _cfg.GuestWantClipboard;
                case "svdrop": return _cfg.GuestWantDragDrop;
                case "svproxy": return _cfg.GuestWantProxy;
                case "svshare": return _cfg.GuestWantFileShare;
                case "svmidi": return _cfg.GuestWantMidi;
                case "svtelemetry": return _cfg.GuestWantTelemetry;
                default: return false;
            }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
            {
                try
                {
                    var ctx = await _listener.GetContextAsync();
                    _ = Task.Run(() => HandleRequest(ctx), ct);
                }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                        _logger.Warn("GuestHub", $"HTTP 循环异常: {ex.Message}");
                }
            }
        }

        private void HandleRequest(HttpListenerContext ctx)
        {
            var req = ctx.Request;
            var resp = ctx.Response;
            try
            {
                // Enforce strict loopback remote endpoint
                var remote = req.RemoteEndPoint?.Address;
                if (remote != null && !IPAddress.IsLoopback(remote))
                {
                    WriteText(resp, 403, "application/json", "{\"ok\":false,\"error\":\"loopback_only\"}");
                    return;
                }

                string path = req.Url?.AbsolutePath ?? "/";
                string method = req.HttpMethod?.ToUpperInvariant() ?? "GET";

                if (method == "GET" && path == "/api/v1/health")
                {
                    string json = JsonHelper.SerializePretty(new Dictionary<string, object>
                    {
                        ["ok"] = true,
                        ["version"] = _cfg.ManagerVersion,
                        ["connected"] = IsGuestConnected,
                        ["proxy_reachable"] = ProxyReachable,
                        ["proxy_port"] = DetectedProxyPort
                    });
                    WriteText(resp, 200, "application/json; charset=utf-8", json);
                    return;
                }

                if (method == "GET" && path == "/api/v1/pair")
                {
                    if (!_cfg.GuestPairingEnabled)
                    {
                        WriteText(resp, 403, "text/plain; charset=utf-8", "pairing_disabled");
                        return;
                    }
                    _logger.Info("GuestHub", "本地客体完成一次安全令牌配对 (/api/v1/pair，令牌已脱敏)");
                    WriteText(resp, 200, "text/plain; charset=utf-8", _token);
                    return;
                }

                // All other endpoints strictly require X-SVMetal-Token authentication
                string provided = req.Headers["X-SVMetal-Token"] ?? "";
                if (!ConstantTimeEquals(provided, _token))
                {
                    WriteText(resp, 401, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"unauthorized\"}");
                    return;
                }

                if (method == "POST" && path == "/api/v1/telemetry")
                {
                    string body = ReadBody(req);
                    HandleTelemetryPost(resp, body);
                    return;
                }

                if (method == "POST" && path == "/api/v1/command/result")
                {
                    string body = ReadBody(req);
                    HandleCommandResultPost(resp, body);
                    return;
                }

                if (method == "GET" && path == "/api/v1/bundle/manifest")
                {
                    HandleBundleManifest(resp);
                    return;
                }

                if (method == "GET" && path.StartsWith("/api/v1/bundle/file/", StringComparison.Ordinal))
                {
                    string name = path.Substring("/api/v1/bundle/file/".Length);
                    HandleBundleFile(resp, name);
                    return;
                }

                WriteText(resp, 404, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"not_found\"}");
            }
            catch (Exception ex)
            {
                try { WriteText(resp, 500, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"internal_error\"}"); } catch { }
                _logger.Warn("GuestHub", $"请求处理异常: {ex.Message}");
            }
        }

        private void HandleTelemetryPost(HttpListenerResponse resp, string body)
        {
            var d = JsonHelper.ParseDict(body);
            var compsRaw = JsonHelper.GetSubDict(d, "components");

            lock (_sync)
            {
                var snap = new GuestTelemetrySnapshot
                {
                    Connected = true,
                    LastHeartbeat = DateTime.Now,
                    AgentVersion = JsonHelper.GetStr(d, "agent_version", "N/A"),
                    MacosVersion = JsonHelper.GetStr(d, "macos_version", "N/A"),
                    DisplayRes = JsonHelper.GetStr(d, "display_res", "N/A"),
                    DisplayHz = JsonHelper.GetStr(d, "display_hz", "N/A"),
                    AudioDevice = JsonHelper.GetStr(d, "audio_device", "N/A"),
                    AudioSampleRate = JsonHelper.GetStr(d, "audio_sr", "N/A"),
                    CpuPercent = JsonHelper.GetNullableDouble(d, "cpu_pct"),
                    MemUsedGiB = JsonHelper.GetNullableDouble(d, "mem_used_gib"),
                    MemTotalGiB = JsonHelper.GetNullableDouble(d, "mem_total_gib"),
                    DiskUsedGiB = JsonHelper.GetNullableDouble(d, "disk_used_gib"),
                    DiskTotalGiB = JsonHelper.GetNullableDouble(d, "disk_total_gib"),
                    NetRxKBps = JsonHelper.GetNullableDouble(d, "net_rx_kbs"),
                    NetTxKBps = JsonHelper.GetNullableDouble(d, "net_tx_kbs"),
                    UptimeSeconds = d.ContainsKey("uptime_sec") && d["uptime_sec"] != null ? (long?)JsonHelper.GetLong(d, "uptime_sec") : null
                };

                foreach (var kv in ComponentLabels)
                {
                    var cd = JsonHelper.GetSubDict(compsRaw, kv.Key);
                    snap.Components[kv.Key] = new GuestComponentStatus
                    {
                        Id = kv.Key,
                        DisplayName = kv.Value,
                        ConfiguredEnabled = GetConfiguredWant(kv.Key),
                        Installed = JsonHelper.GetBool(cd, "installed", false),
                        Running = JsonHelper.GetBool(cd, "running", false),
                        Connected = JsonHelper.GetBool(cd, "connected", false),
                        Version = JsonHelper.GetStr(cd, "version", "N/A"),
                        State = JsonHelper.GetStr(cd, "state", "未知"),
                        Pid = JsonHelper.GetInt(cd, "pid", 0)
                    };
                }
                LatestTelemetry = snap;
            }

            var desired = BuildDesiredConfig();
            string hash = ComputeDesiredConfigHash(desired);
            var cmds = new List<Dictionary<string, object>>();
            lock (_sync)
            {
                while (_pendingCommands.Count > 0 && cmds.Count < 8)
                    cmds.Add(_pendingCommands.Dequeue());
            }

            string reply = JsonHelper.SerializePretty(new Dictionary<string, object>
            {
                ["ok"] = true,
                ["config_hash"] = hash,
                ["desired_config"] = desired,
                ["commands"] = cmds
            });
            WriteText(resp, 200, "application/json; charset=utf-8", reply);
            GuestStateChanged?.Invoke();
        }

        private void HandleCommandResultPost(HttpListenerResponse resp, string body)
        {
            var d = JsonHelper.ParseDict(body);
            string id = JsonHelper.GetStr(d, "id", "");
            bool ok = JsonHelper.GetBool(d, "ok", false);
            string comp = JsonHelper.GetStr(d, "component", "");
            string msg = JsonHelper.GetStr(d, "message", JsonHelper.GetStr(d, "error", ok ? "OK" : "FAILED"));

            lock (_sync)
            {
                var rec = _commandHistory.FirstOrDefault(r => r.Id == id);
                if (rec != null)
                {
                    rec.Completed = true;
                    rec.Ok = ok;
                    rec.Message = msg;
                    if (string.IsNullOrEmpty(comp)) comp = rec.Component;
                }
                if (!string.IsNullOrEmpty(comp))
                {
                    _componentLastErrors[comp] = ok ? "无" : msg;
                }
            }
            _logger.Info("GuestHub", $"客体命令回报 id={id} ok={ok} comp={comp} msg={msg}");
            WriteText(resp, 200, "application/json; charset=utf-8", "{\"ok\":true}");
            GuestStateChanged?.Invoke();
        }

        private Dictionary<string, string> ResolveBundleFiles()
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            string agentDir = Path.Combine(_managerRoot, "guest-agent");
            AddIfExists(map, "svguest-agent.pl", Path.Combine(agentDir, "svguest-agent.pl"));

            var coreRoot = _adapterGetter?.Invoke()?.Runtime?.RootPath;
            if (!string.IsNullOrEmpty(coreRoot) && Directory.Exists(coreRoot))
            {
                // Public repo layout (core/tools-iso/payload/...) first, with legacy R&D layout fallback
                string isoPayload = Path.Combine(coreRoot, @"tools-iso\payload");
                AddFirstExists(map, "svclip-agent.pl",  Path.Combine(isoPayload, @"clipboard\svclip-agent.pl"),  Path.Combine(coreRoot, @"clipboard\macos\svclip-agent.pl"));
                AddFirstExists(map, "svclip-ctl.sh",    Path.Combine(isoPayload, @"clipboard\svclip-ctl.sh"),    Path.Combine(coreRoot, @"clipboard\macos\svclip-ctl.sh"));
                AddFirstExists(map, "svdrop-agent.pl",  Path.Combine(isoPayload, @"transfer\svdrop-agent.pl"),   Path.Combine(coreRoot, @"transfer\macos\svdrop-agent.pl"));
                AddFirstExists(map, "svdrop-ctl.sh",    Path.Combine(isoPayload, @"transfer\svdrop-ctl.sh"),     Path.Combine(coreRoot, @"transfer\macos\svdrop-ctl.sh"));
                AddFirstExists(map, "svshare-mount.sh", Path.Combine(isoPayload, @"share\svshare-mount.sh"),     Path.Combine(coreRoot, @"share\macos\svshare-mount.sh"));
                AddFirstExists(map, "svaudio-check.sh", Path.Combine(isoPayload, @"audio\svaudio-check.sh"),     Path.Combine(coreRoot, @"audio\macos\svaudio-check.sh"));
                AddFirstExists(map, "svproxy.sh",       Path.Combine(isoPayload, @"network\svproxy.sh"),         Path.Combine(coreRoot, @"network\macos\svproxy.sh"));
            }
            return map;
        }

        private static void AddFirstExists(Dictionary<string, string> map, string name, params string[] candidates)
        {
            foreach (string c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c))
                {
                    map[name] = c;
                    return;
                }
            }
        }

        private static void AddIfExists(Dictionary<string, string> map, string name, string fullPath)
        {
            if (File.Exists(fullPath)) map[name] = fullPath;
        }

        private void HandleBundleManifest(HttpListenerResponse resp)
        {
            var files = ResolveBundleFiles();
            var entries = new List<Dictionary<string, object>>();
            foreach (var kv in files.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                byte[] bytes = File.ReadAllBytes(kv.Value);
                using (var sha = SHA256.Create())
                {
                    string hex = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                    entries.Add(new Dictionary<string, object>
                    {
                        ["name"] = kv.Key,
                        ["size"] = bytes.Length,
                        ["sha256"] = hex
                    });
                }
            }
            string json = JsonHelper.SerializePretty(new Dictionary<string, object>
            {
                ["version"] = _cfg.ManagerVersion,
                ["files"] = entries
            });
            WriteText(resp, 200, "application/json; charset=utf-8", json);
        }

        private void HandleBundleFile(HttpListenerResponse resp, string name)
        {
            if (string.IsNullOrEmpty(name) || name.Contains("..") || !Regex.IsMatch(name, "^[A-Za-z0-9._\\-]+$"))
            {
                WriteText(resp, 403, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"invalid_filename\"}");
                return;
            }
            var files = ResolveBundleFiles();
            if (!files.TryGetValue(name, out string fullPath) || !File.Exists(fullPath))
            {
                WriteText(resp, 404, "application/json; charset=utf-8", "{\"ok\":false,\"error\":\"file_not_found\"}");
                return;
            }
            byte[] data = File.ReadAllBytes(fullPath);
            resp.StatusCode = 200;
            resp.ContentType = "application/octet-stream";
            resp.ContentLength64 = data.Length;
            resp.OutputStream.Write(data, 0, data.Length);
            resp.OutputStream.Close();
        }

        private static string ReadBody(HttpListenerRequest req)
        {
            using (var sr = new StreamReader(req.InputStream, Encoding.UTF8))
            {
                char[] buf = new char[256 * 1024];
                int n = sr.Read(buf, 0, buf.Length);
                return new string(buf, 0, n);
            }
        }

        private static void WriteText(HttpListenerResponse resp, int status, string contentType, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            resp.StatusCode = status;
            resp.ContentType = contentType;
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        }

        private static bool ConstantTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
