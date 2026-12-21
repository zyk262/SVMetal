using System;
using System.Collections.Generic;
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

        public NetworkDiagnosticReport RunDiagnostics(ICoreAdapter adapter)
        {
            var prof = adapter.ReadProfile();
            var rep = new NetworkDiagnosticReport
            {
                CheckedAt = DateTime.Now,
                NetworkEnabled = prof.Network,
                NicModel = prof.NicModel,
                MacAddress = prof.Mac,
                ProxyEndpoint = $"{_cfg.ProxyHost}:{_cfg.ProxyPort}",
                ProxyReachable = TestTcpConnect(_cfg.ProxyHost, _cfg.ProxyPort, 600)
            };

            bool qemuRunning = DiskManagerService.IsAnyQemuRunning();
            AddPortCheck(rep, "宿主本地代理 (只读检测)", "TCP", _cfg.ProxyPort,
                rep.ProxyReachable ? "端口可达（客体经 10.0.2.2:" + _cfg.ProxyPort + " 使用）" : "未检测到监听（若需代理请在宿主机启动本地代理服务）");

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
            bool listening = proto == "TCP" ? TelemetryService.IsTcpPortListening(port) : TelemetryService.IsUdpPortListening(port);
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
            sb.AppendLine($"NAT 网络开关: {(r.NetworkEnabled ? "已启用 (QEMU user-mode SLIRP, ipv6=off)" : "已关闭 (-nic none)")}");
            sb.AppendLine($"虚拟网卡模型: {r.NicModel}  MAC: {r.MacAddress}");
            sb.AppendLine($"预期客体网络: IP={r.ExpectedGuestIp} | 网关={r.ExpectedGateway} | DNS={r.ExpectedDns}");
            sb.AppendLine($"实际客体 IP : {r.ActualGuestIp}");
            sb.AppendLine($"宿主代理检测: {r.ProxyEndpoint} -> {(r.ProxyReachable ? "TCP 握手正常" : "不可达")}（未修改防火墙或宿主机代理配置）");
            sb.AppendLine("本地服务与端口状态:");
            foreach (var s in r.Services)
                sb.AppendLine($"  - {s.ServiceName} [{s.Protocol}:{s.Port}] 监听={s.Listening} | {s.StatusNote}");
            return sb.ToString();
        }
    }
}
