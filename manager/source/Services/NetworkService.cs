using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class NetworkService
    {
        private readonly ManagerConfig _cfg;
        private readonly ManagerLogger _logger;

        public NetworkService(ManagerConfig cfg, ManagerLogger logger)
        {
            _cfg = cfg;
            _logger = logger;
        }

        public GlobalProxyLiveStatus ReadGlobalProxyLiveStatus(ICoreAdapter adapter)
        {
            var st = new GlobalProxyLiveStatus();
            if (adapter == null) return st;

            bool supported = adapter.Runtime.Manifest.Capabilities.GlobalProxy;
            var prof = adapter.ReadProfile();
            bool vmRunning = VmIdentityService.TryGetActiveSession(adapter.Runtime.TiWorkPath, out _);
            st.Supported = supported;
            st.Enabled = prof.GlobalProxy;
            st.NetworkEnabled = prof.Network;
            st.VmRunning = vmRunning;

            if (!supported)
            {
                st.State = "unsupported";
                st.StatusBadge = "当前 Core 不支持";
                st.Detail = $"当前为 {adapter.Runtime.Manifest.Id}，请切换至 Core v0.8.3+ 以启用全局透明代理。";
                return st;
            }

            if (!prof.Network)
            {
                st.State = "disabled";
                st.StatusBadge = "网络已关闭";
                st.Detail = "当前 NAT 网络开关处于关闭状态（-nic none）。";
                return st;
            }

            // 1. Check live svnet_tproxy gateway status file when VM is running
            string gwFile = Path.Combine(adapter.Runtime.TiWorkPath, "proxy-gw-status.json");
            if (File.Exists(gwFile))
            {
                try
                {
                    var d = JsonHelper.ParseDict(VmIdentityService.ReadAllTextShared(gwFile));
                    int gwPid = JsonHelper.GetInt(d, "pid", 0);
                    bool running = JsonHelper.GetBool(d, "running", false) && IsPidAlive(gwPid);
                    if (running)
                    {
                        string gwState = JsonHelper.GetStr(d, "state", "blocked_proxy_down");
                        st.GatewayRunning = true;
                        st.QemuConnected = JsonHelper.GetBool(d, "qemu_connected", false);
                        st.ActiveProxy = JsonHelper.GetStr(d, "active_proxy", "");
                        st.ActiveProxyName = JsonHelper.GetStr(d, "active_proxy_name", "");
                        st.ActiveTcp = JsonHelper.GetLong(d, "active_tcp", 0);
                        st.ActiveUdp = JsonHelper.GetLong(d, "active_udp", 0);
                        st.TotalDns = JsonHelper.GetLong(d, "total_dns", 0);
                        st.BlockedTotal = JsonHelper.GetLong(d, "blocked_total", 0);

                        if (string.Equals(gwState, "connected", StringComparison.OrdinalIgnoreCase))
                        {
                            st.State = "connected";
                            st.StatusBadge = $"已连接 · {st.ActiveProxyName} ({st.ActiveProxy})";
                            st.Detail = $"全局透明代理运行中（TCP/UDP/DNS 全覆盖，断代理自动阻断）· 活跃 TCP={st.ActiveTcp} UDP={st.ActiveUdp} DNS={st.TotalDns}";
                        }
                        else
                        {
                            st.State = "blocked_proxy_down";
                            st.StatusBadge = "代理已断开 · 外网已阻断 (防直连)";
                            st.Detail = $"未检测到宿主机代理，已自动阻断外网流量（累计阻断 {st.BlockedTotal} 次）；10.0.2.2 本地通信不受影响，宿主机代理恢复后自动重连。";
                        }
                        return st;
                    }
                }
                catch { }
            }

            // 2. Gateway is not currently running (VM stopped, or VM was started in direct NAT mode)
            if (!prof.GlobalProxy)
            {
                st.State = "disabled";
                st.StatusBadge = "已关闭 · 直连 NAT";
                st.Detail = vmRunning
                    ? "当前虚拟机以普通 QEMU NAT 模式运行；开启开关后将在下次启动生效。"
                    : "当前使用普通 QEMU NAT 模式；开启后全部外网 TCP/UDP/DNS 将走宿主机代理。";
                return st;
            }

            // Probe host SOCKS5 proxies read-only (v2rayN 10808 / Clash Verge Rev 7897 / Clash 7890)
            var found = DetectHostSocks5Proxy(prof.GlobalProxyAddr);
            if (found.ok)
            {
                st.State = "ready_connected";
                st.ActiveProxy = found.addr;
                st.ActiveProxyName = found.name;
                st.StatusBadge = vmRunning
                    ? $"已开启 (下次启动生效) · 检测到 {found.name} ({found.addr})"
                    : $"已就绪 · {found.name} ({found.addr})";
                st.Detail = vmRunning
                    ? "当前虚拟机启动时未启用透明代理网关；正常关机并重启虚拟机后生效。"
                    : "宿主机代理在线；启动虚拟机后将自动接管全部外网 TCP/UDP/DNS 流量（不修改 macOS 系统代理）。";
            }
            else
            {
                st.State = "ready_proxy_down";
                st.StatusBadge = "代理未运行 · 启动后将阻断外网";
                st.Detail = "未检测到宿主机 SOCKS5 代理（v2rayN:10808 / Clash Verge Rev:7897 / Clash:7890）；请在宿主机启动代理后联网，本地通信不受影响。";
            }
            return st;
        }

        private static bool IsPidAlive(int pid)
        {
            if (pid <= 0) return false;
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    return !p.HasExited;
                }
            }
            catch { return false; }
        }

        public static (bool ok, string name, string addr) DetectHostSocks5Proxy(string customAddr = "")
        {
            var candidates = new List<(string name, string host, int port)>();
            if (!string.IsNullOrWhiteSpace(customAddr))
            {
                var parts = customAddr.Trim().Split(':');
                if (parts.Length == 2 && int.TryParse(parts[1], out int cp))
                    candidates.Add(("自定义代理", parts[0], cp));
            }
            else
            {
                candidates.Add(("v2rayN", "127.0.0.1", 10808));
                candidates.Add(("Clash Verge Rev", "127.0.0.1", 7897));
                candidates.Add(("Clash", "127.0.0.1", 7890));
            }

            foreach (var c in candidates)
            {
                if (TestSocks5Outbound(c.host, c.port, 1600))
                    return (true, c.name, $"{c.host}:{c.port}");
            }
            return (false, "", "");
        }

        public static bool TestSocks5Outbound(string host, int port, int timeoutMs = 1600)
        {
            try
            {
                using (var cli = new TcpClient())
                {
                    var ar = cli.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(450)) return false;
                    cli.EndConnect(ar);
                    cli.ReceiveTimeout = timeoutMs;
                    cli.SendTimeout = timeoutMs;
                    var ns = cli.GetStream();
                    // 1. SOCKS5 greeting
                    ns.Write(new byte[] { 0x05, 0x01, 0x00 }, 0, 3);
                    byte[] resp = new byte[2];
                    if (!ReadExact(ns, resp, 2) || resp[0] != 0x05 || resp[1] != 0x00) return false;
                    // 2. CONNECT 1.1.1.1:53 + minimal DNS query (rejects idle helper ports with no active outbound)
                    ns.Write(new byte[] { 0x05, 0x01, 0x00, 0x01, 1, 1, 1, 1, 0x00, 0x35 }, 0, 10);
                    byte[] hdr = new byte[4];
                    if (!ReadExact(ns, hdr, 4) || hdr[0] != 0x05 || hdr[1] != 0x00) return false;
                    int skip = hdr[3] == 0x01 ? 6 : (hdr[3] == 0x04 ? 18 : 0);
                    if (hdr[3] == 0x03)
                    {
                        byte[] dl = new byte[1];
                        if (!ReadExact(ns, dl, 1)) return false;
                        skip = dl[0] + 2;
                    }
                    if (skip > 0 && !ReadExact(ns, new byte[skip], skip)) return false;

                    byte[] q = new byte[] {
                        0x00, 0x1e, // TCP DNS length = 30
                        0x53, 0x56, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                        0x07, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
                        0x03, (byte)'c', (byte)'o', (byte)'m', 0x00, 0x00, 0x01, 0x00, 0x01
                    };
                    ns.Write(q, 0, q.Length);
                    byte[] lenBuf = new byte[2];
                    if (!ReadExact(ns, lenBuf, 2)) return false;
                    int ansLen = (lenBuf[0] << 8) | lenBuf[1];
                    if (ansLen < 12 || ansLen > 4096) return false;
                    byte[] ans = new byte[ansLen];
                    if (!ReadExact(ns, ans, ansLen)) return false;
                    return (ans[3] & 0x0f) == 0;
                }
            }
            catch { return false; }
        }

        private static bool ReadExact(NetworkStream ns, byte[] buf, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = ns.Read(buf, got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        public NetworkDiagnosticReport RunDiagnostics(ICoreAdapter adapter)
        {
            var prof = adapter.ReadProfile();
            var gp = ReadGlobalProxyLiveStatus(adapter);
            var detected = DetectHostSocks5Proxy(prof.GlobalProxyAddr);
            var rep = new NetworkDiagnosticReport
            {
                CheckedAt = DateTime.Now,
                NetworkEnabled = prof.Network,
                GlobalProxyStatus = gp,
                NicModel = prof.NicModel,
                MacAddress = prof.Mac,
                ProxyEndpoint = detected.ok ? $"{detected.name} ({detected.addr})" : $"{_cfg.ProxyHost}:{_cfg.ProxyPort}",
                ProxyReachable = detected.ok || (_cfg.ProxyPort > 0 && TestTcpConnect(_cfg.ProxyHost, _cfg.ProxyPort, 600))
            };

            if (gp.Supported && gp.Enabled)
            {
                rep.ExpectedGuestIp = "10.0.2.15 (svnet_tproxy DHCP)";
                rep.ExpectedGateway = "10.0.2.2 (透明网关 · 本地服务直通)";
                rep.ExpectedDns = "10.0.2.3 (SOCKS5 TCP DNS · 零泄露)";
            }

            bool qemuRunning = VmIdentityService.TryGetActiveSession(adapter.Runtime.TiWorkPath, out _);
            AddPortCheck(rep, "宿主机 SOCKS5 代理 (v2rayN/Clash 只读检测)", "TCP",
                detected.ok ? int.Parse(detected.addr.Split(':')[1]) : _cfg.ProxyPort,
                detected.ok
                    ? $"SOCKS5 握手正常 ({detected.name} {detected.addr})"
                    : "未检测到活跃 SOCKS5 代理（如需全局代理请在宿主机启动 v2rayN 或 Clash Verge Rev）");

            bool wd = TelemetryService.IsTcpPortListening(prof.FileSharePort);
            AddPortCheck(rep, "SVShare WebDAV 本地文件共享", "TCP", prof.FileSharePort,
                wd ? (qemuRunning ? "运行中（供客体 10.0.2.2:" + prof.FileSharePort + " 挂载）" : "端口已被其他程序占用（可能冲突）")
                   : (prof.FileShare ? "已配置开启（随虚拟机启动）" : "已关闭"));

            bool tr = TelemetryService.IsTcpPortListening(prof.DropPort);
            AddPortCheck(rep, "SVTransfer 拖拽文件传输服务", "TCP", prof.DropPort,
                tr ? (qemuRunning
                        ? "运行中（独占绑定 127.0.0.1:" + prof.DropPort + "）"
                        : "警告：虚拟机未运行但端口仍在监听（可能为旧会话残留或独立测试服务占用）")
                   : (prof.DragDrop ? "已配置开启（随虚拟机独占启动）" : "已关闭"));

            bool midi = TelemetryService.IsUdpPortListening(prof.MidiPort);
            AddPortCheck(rep, "SVMIDI RTP-MIDI 控制端口", "UDP", prof.MidiPort,
                midi ? (qemuRunning ? "运行中（客体经 10.0.2.2:" + prof.MidiPort + " 连接）" : "UDP 端口已被占用（可能冲突）")
                     : (prof.Midi ? "已配置开启（随虚拟机启动）" : "已关闭"));

            bool hub = TelemetryService.IsTcpPortListening(_cfg.GuestHubPort);
            AddPortCheck(rep, "SVMetal 统一客体管理中心 (GuestHub)", "TCP", _cfg.GuestHubPort,
                hub ? "运行中（仅限 127.0.0.1 本地环回，客体经 10.0.2.2:" + _cfg.GuestHubPort + " 鉴权接入）"
                    : "未监听（检查 Manager 端口占用）");

            return rep;
        }

        private static void AddPortCheck(NetworkDiagnosticReport rep, string name, string proto, int port, string note)
        {
            bool listening = port > 0 && (proto == "TCP" ? TelemetryService.IsTcpPortListening(port) : TelemetryService.IsUdpPortListening(port));
            rep.Services.Add(new PortStatusItem
            {
                ServiceName = name,
                Protocol = proto,
                Port = port,
                Listening = listening,
                StatusNote = note
            });
        }

        public static bool TestTcpConnect(string host, int port, int timeoutMs = 800)
        {
            if (port <= 0) return false;
            try
            {
                using (var cli = new TcpClient())
                {
                    var ar = cli.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) return false;
                    cli.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        public string BuildReportText(NetworkDiagnosticReport r)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"=== SVMetal 网络诊断报告 ({r.CheckedAt:yyyy-MM-dd HH:mm:ss}) ===");
            sb.AppendLine($"网络开关    : {(r.NetworkEnabled ? (r.GlobalProxyStatus.Enabled && r.GlobalProxyStatus.Supported ? "已启用 (全局透明代理网关 svnet_tproxy, Fail-Closed)" : "已启用 (QEMU user-mode SLIRP, ipv6=off)") : "已关闭 (-nic none)")}");
            sb.AppendLine($"全局代理状态: {r.GlobalProxyStatus.StatusBadge}");
            if (!string.IsNullOrEmpty(r.GlobalProxyStatus.Detail))
                sb.AppendLine($"全局代理说明: {r.GlobalProxyStatus.Detail}");
            sb.AppendLine($"虚拟网卡模型: {r.NicModel}  MAC: {r.MacAddress}");
            sb.AppendLine($"预期客体网络: IP={r.ExpectedGuestIp} | 网关={r.ExpectedGateway} | DNS={r.ExpectedDns}");
            sb.AppendLine($"实际客体 IP : {r.ActualGuestIp}");
            sb.AppendLine($"宿主代理检测: {r.ProxyEndpoint} -> {(r.ProxyReachable ? "可用" : "不可达")}（未修改防火墙、v2rayN 或 Clash 配置）");
            sb.AppendLine("本地服务与端口状态:");
            foreach (var s in r.Services)
                sb.AppendLine($"  - {s.ServiceName} [{s.Protocol}:{s.Port}] 监听={s.Listening} | {s.StatusNote}");
            return sb.ToString();
        }
    }
}
