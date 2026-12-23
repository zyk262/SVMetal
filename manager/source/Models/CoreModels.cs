using System;
using System.Collections.Generic;

namespace SVMetalManager.Models
{
    public enum VmState
    {
        Unprepared,      // 未准备
        Stopped,         // 已关闭
        PreparingDisk,   // 正在准备磁盘
        SecurityChecking,// 正在安全检查
        StartingMonitor, // 正在启动监控
        Starting,        // 正在启动
        Running,         // 运行中
        Stopping,        // 正在关闭
        AbnormalExit,    // 异常退出
        SecurityLocked   // 安全锁定
    }

    public static class VmStateExtensions
    {
        public static string ToDisplayName(this VmState s)
        {
            switch (s)
            {
                case VmState.Unprepared: return "未准备";
                case VmState.Stopped: return "已关闭";
                case VmState.PreparingDisk: return "正在准备磁盘";
                case VmState.SecurityChecking: return "正在安全检查";
                case VmState.StartingMonitor: return "正在启动监控";
                case VmState.Starting: return "正在启动";
                case VmState.Running: return "运行中";
                case VmState.Stopping: return "正在关闭";
                case VmState.AbnormalExit: return "异常退出";
                case VmState.SecurityLocked: return "安全锁定";
                default: return s.ToString();
            }
        }
    }

    public class CoreCapabilities
    {
        public bool WindowScaling { get; set; }
        public bool HighResolution { get; set; }
        public bool HighRefresh120 { get; set; }
        public bool DecoupledDisk { get; set; }
        public bool GuestAgent { get; set; }
        public bool Clipboard { get; set; }
        public bool Network { get; set; }
        public bool GlobalProxy { get; set; }
        public bool ToolsIso { get; set; }
        public bool AudioSwitch { get; set; }
        public bool Midi { get; set; }
        public bool FileShare { get; set; }
        public bool DragDrop { get; set; }
        public bool UsbPassthrough { get; set; }
        public bool DynamicCpuMem { get; set; }
    }

    public class CoreAdapterManifest
    {
        public string Id { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public string Version { get; set; } = "";
        public string ReleaseDate { get; set; } = "";
        public string RelativeRoot { get; set; } = "";
        public string TiOutputRel { get; set; } = "scripts";
        public string TiWorkRel { get; set; } = "work";
        public string ToolsIsoRel { get; set; } = "";
        public string SharedDirRel { get; set; } = "shared";
        public string TransferScriptRel { get; set; } = "";
        public bool IsReadOnlyBaseline { get; set; }
        public bool AllowLaunch { get; set; } = true;
        public bool AllowEditConfig { get; set; } = true;
        public string AcceptanceStatus { get; set; } = "";
        public string MacosVersion { get; set; } = "macOS Tahoe 26.7.4 (25G429)";
        public List<string> Features { get; set; } = new List<string>();
        public CoreCapabilities Capabilities { get; set; } = new CoreCapabilities();
    }

    public class CoreVersionRuntime
    {
        public CoreAdapterManifest Manifest { get; set; } = new CoreAdapterManifest();
        public string RootPath { get; set; } = "";
        public string TiOutputPath { get; set; } = "";
        public string TiWorkPath { get; set; } = "";
        public string DiskPath { get; set; } = "";
        public bool IsDecoupledDisk { get; set; }
        public string DiskSourceLabel { get; set; } = "版本独立目录";
        public string SharedDirPath { get; set; } = "";
        public string ToolsIsoPath { get; set; } = "";
        public bool IsInstalled { get; set; }
        public bool DiskReady { get; set; }
        public bool HasStopLock { get; set; }
        public string StopLockReason { get; set; } = "";
        public int ManifestEntryCount { get; set; }
        public bool ManifestIntact { get; set; }
        public string IntegritySummary { get; set; } = "";
    }

    public class VmProfile
    {
        // Read-only hardware spec from args.json / vm.toml (cannot be dynamically changed while Core hardcodes them)
        public int CpuCores { get; set; } = 8;
        public int MemoryMiB { get; set; } = 32768;

        // Configurable offline settings (written to profile.json via Switch-Profile.ps1)
        public string GuestMode { get; set; } = "1280x720";
        public int GuestScale { get; set; } = 1;
        public int RefreshHz { get; set; } = 60;
        public string WindowMode { get; set; } = "windowed";       // windowed | fullscreen
        public string DisplayPreset { get; set; } = "safe-720p60"; // 6 presets in v0.8.0
        public string DiskPath { get; set; } = "";                 // empty = auto (unified daily disk if present, else local)
        public int ResizeDebounceMs { get; set; } = 40;
        public int HostSwapchainMaxWidth { get; set; } = 4096;
        public int HostSwapchainMaxHeight { get; set; } = 2560;

        public bool Clipboard { get; set; } = true;
        public bool Network { get; set; } = true;
        public bool GlobalProxy { get; set; }
        public string GlobalProxyAddr { get; set; } = "";
        public string NicModel { get; set; } = "virtio-net-pci";
        public string Mac { get; set; } = "52:54:00:aa:bb:cc";
        public bool ToolsIso { get; set; } = true;

        public bool Audio { get; set; } = true;
        public string AudioBackend { get; set; } = "dsound";
        public string AudioDevice { get; set; } = "virtio-sound";
        public string AudioProfile { get; set; } = "studio";
        public string AudioFormat { get; set; } = "auto";
        public int AudioSampleRate { get; set; } = 48000;
        public bool AudioAutoSampleRate { get; set; } = true;
        public int AudioBufferSamples { get; set; } = 512;
        public bool AudioInput { get; set; }
        public bool AudioDiagTrace { get; set; } = true;
        public string QemuPriority { get; set; } = "above_normal";

        public bool Midi { get; set; }
        public int MidiPort { get; set; } = 5004;

        public bool FileShare { get; set; }
        public int FileSharePort { get; set; } = 18080;

        public bool DragDrop { get; set; } = true;
        public string DropTarget { get; set; } = "desktop";
        public int DropPort { get; set; } = 18090;
        public bool DropUi { get; set; } = true;

        public bool GuestAgent { get; set; } = true;
        public int GuestHubPort { get; set; } = 18095;

        public bool UsbPassthrough { get; set; }
        public List<string> UsbWhitelist { get; set; } = new List<string>();
    }

    public class ManagerConfig
    {
        public string ManagerVersion { get; set; } = "0.2.6";
        public string SvmetalRoot { get; set; } = ""; // auto-resolved relative to Manager executable
        public string SelectedCoreId { get; set; } = "v0.8.4.1";
        public string Theme { get; set; } = "Dark"; // Dark | Light
        public int TelemetryIntervalMs { get; set; } = 1000;
        public bool MinimizeToTrayOnClose { get; set; } = true;
        public string ProxyHost { get; set; } = "127.0.0.1";
        public int ProxyPort { get; set; } = 0; // 0 = disabled (user-configured optional local proxy)
        public bool ProxyAutoDetect { get; set; } = false;
        public string LastPreset { get; set; } = "safe-720p60";
        public string AllowedGpuUuid { get; set; } = ""; // populated from core/config/gpu.json or Settings
        public string AllowedGpuName { get; set; } = "NVIDIA GeForce (configure in core/config/gpu.json)";
        public string AllowedGpuPciId { get; set; } = "";

        // Manager v0.2.0 built-in Unified Guest Enhancement Hub settings
        public int GuestHubPort { get; set; } = 18095;
        public bool GuestPairingEnabled { get; set; } = true;
        public bool GuestAutoStart { get; set; } = true;
        public bool GuestWantClipboard { get; set; } = true;
        public bool GuestWantDragDrop { get; set; } = true;
        public bool GuestWantProxy { get; set; } = false;
        public bool GuestWantFileShare { get; set; } = false;
        public bool GuestWantMidi { get; set; } = false;
        public bool GuestWantTelemetry { get; set; } = true;
    }

    public class GuestComponentStatus
    {
        public string Id { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public bool ConfiguredEnabled { get; set; }
        public bool Installed { get; set; }
        public bool Running { get; set; }
        public bool Connected { get; set; }
        public string Version { get; set; } = "N/A";
        public string State { get; set; } = "未连接";
        public int Pid { get; set; }
        public string LastError { get; set; } = "无";
    }

    public class GuestTelemetrySnapshot
    {
        public bool Connected { get; set; }
        public DateTime LastHeartbeat { get; set; } = DateTime.MinValue;
        public string AgentVersion { get; set; } = "N/A";
        public string MacosVersion { get; set; } = "N/A";
        public string DisplayRes { get; set; } = "N/A";
        public string DisplayHz { get; set; } = "N/A";
        public string AudioDevice { get; set; } = "N/A";
        public string AudioSampleRate { get; set; } = "N/A";
        public double? CpuPercent { get; set; }
        public double? MemUsedGiB { get; set; }
        public double? MemTotalGiB { get; set; }
        public double? DiskUsedGiB { get; set; }
        public double? DiskTotalGiB { get; set; }
        public double? NetRxKBps { get; set; }
        public double? NetTxKBps { get; set; }
        public long? UptimeSeconds { get; set; }
        public Dictionary<string, GuestComponentStatus> Components { get; set; } =
            new Dictionary<string, GuestComponentStatus>(StringComparer.OrdinalIgnoreCase);
    }

    public class GuestCommandRecord
    {
        public string Id { get; set; } = "";
        public DateTime EnqueuedAt { get; set; } = DateTime.Now;
        public string Op { get; set; } = "";
        public string Component { get; set; } = "";
        public string Action { get; set; } = "";
        public bool Completed { get; set; }
        public bool Ok { get; set; }
        public string Message { get; set; } = "";
    }

    public class SharedDiskEntry
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public string Path { get; set; } = "";
        public string Format { get; set; } = "qcow2";
        public string Role { get; set; } = "daily";
        public bool ReadOnly { get; set; }
        public bool Exists { get; set; }
        public double ActualGiB { get; set; }
        public bool HasLockFile { get; set; }
        public string LockInfo { get; set; } = "";
        public List<string> CompatibleCores { get; set; } = new List<string>();
        public string Notes { get; set; } = "";
    }

    public class TelemetrySnapshot
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;

        // Host CPU & Memory (Real)
        public double HostCpuPercent { get; set; }
        public double HostTotalPhysGiB { get; set; }
        public double HostUsedPhysGiB { get; set; }
        public double HostAvailPhysGiB { get; set; }
        public double HostAvailCommitGiB { get; set; }
        public double HostTotalCommitGiB { get; set; }

        // QEMU Process (Real when running, null/0 when stopped)
        public bool QemuRunning { get; set; }
        public int QemuPid { get; set; }
        public double QemuCpuPercent { get; set; }
        public double QemuMemoryMiB { get; set; }
        public double QemuDiskReadMBs { get; set; }
        public double QemuDiskWriteMBs { get; set; }

        // RTX 5060 Ti GPU (Real via nvidia-smi & guard-*.csv)
        public bool GpuAvailable { get; set; }
        public string GpuName { get; set; } = "不可用";
        public string GpuUuid { get; set; } = "不可用";
        public bool GpuUuidMatches { get; set; }
        public double GpuUtilPercent { get; set; }
        public double GpuVramUsedMiB { get; set; }
        public double GpuVramTotalMiB { get; set; }
        public double GpuTempC { get; set; }
        public double GpuPowerW { get; set; }
        public double GpuCoreClockMHz { get; set; }
        public double GpuMemClockMHz { get; set; }
        public string GpuPcieLink { get; set; } = "不可用";
        public long? PcieReplayCount { get; set; }
        public long? PcieReplayRollover { get; set; }
        public string QemuGpuEngineActivity { get; set; } = "虚拟机未运行";

        // Graphics (Real parsed from active/latest qemu.log + v0.8.0 SV080 perf)
        public double? HostPresentHz { get; set; }
        public double? HostFrameTimeMs { get; set; }
        public int? DeclaredRefreshHz { get; set; }
        public double? GuestNewFps { get; set; }
        public double? HostUniqueFps { get; set; }
        public double? DuplicateFramePct { get; set; }
        public double? FrameTimeAvgMs { get; set; }
        public double? FrameTimeP95Ms { get; set; }
        public double? FrameTimeP99Ms { get; set; }
        public double? PresentAcquireMs { get; set; }
        public double? PresentSubmitMs { get; set; }
        public long? DroppedFrames { get; set; }
        public long? CoalescedFrames { get; set; }
        public string VulkanPresentMode { get; set; } = "N/A";
        public string GuestResolution { get; set; } = "不可用";
        public string HostSwapchainResolution { get; set; } = "不可用";
        public int SwapchainRebuildCount { get; set; }
        public int VulkanErrorCount { get; set; }
        public int DeviceLostCount { get; set; }
        public string ActiveRunName { get; set; } = "无";

        // Disk & Network & Services
        public double DiskActualGiB { get; set; }
        public bool DiskExists { get; set; }
        public double HostNetRxKBps { get; set; }
        public double HostNetTxKBps { get; set; }
        public double TransferSpeedMBs { get; set; }
        public bool MonitorAlive { get; set; }
        public bool WebDavAlive { get; set; }
        public bool TransferAlive { get; set; }
        public bool MidiAlive { get; set; }
        public bool ClipboardAlive { get; set; }
        public bool GuestHubAlive { get; set; }
        public bool GuestAgentConnected { get; set; }

        // Real macOS Guest Telemetry (populated ONLY by authenticated svguest-agent.pl; N/A when disconnected)
        public GuestTelemetrySnapshot Guest { get; set; } = new GuestTelemetrySnapshot();

        // Audio (Real Windows CoreAudio COM + Real QEMU dsound/virtio-snd trace metrics; N/A when unavailable)
        public bool AudioEnabled { get; set; }
        public string AudioBackend { get; set; } = "关闭";
        public string AudioDevice { get; set; } = "关闭";
        public int AudioSampleRate { get; set; }
        public int AudioBufferSamples { get; set; }
        public bool AudioInputEnabled { get; set; }
        public bool AudioDiagTraceEnabled { get; set; }
        public string AudioEndpointName { get; set; } = "不可用";
        public string AudioEndpointMixFormat { get; set; } = "不可用";
        public double AudioEndpointVolumePct { get; set; }
        public bool AudioEndpointMuted { get; set; }
        public bool AudioSessionFound { get; set; }
        public string AudioSessionState { get; set; } = "无会话";
        public double AudioSessionVolumePct { get; set; }
        public bool AudioSessionMuted { get; set; }
        public float AudioSessionPeak { get; set; }
        public bool AudioCaptureBtHfpRisk { get; set; }
        public string AudioCaptureEndpointName { get; set; } = "";
        public string AudioDefaultCaptureName { get; set; } = "不可用";
        public string AudioDefaultCaptureMixFormat { get; set; } = "不可用";
        public double AudioDefaultCaptureVolumePct { get; set; }
        public bool AudioDefaultCaptureMuted { get; set; }
        public float AudioDefaultCapturePeak { get; set; }
        public bool AudioMicPrivacyAllowed { get; set; } = true;
        public bool AudioCaptureSessionFound { get; set; }
        public string AudioCaptureSessionState { get; set; } = "无会话";
        public int? AudioDsoBufferBytes { get; set; }
        public string AudioDsoWaveFormat { get; set; } = "N/A";
        public int? AudioDsoGaps { get; set; }
        public long? AudioDsoMarginUs { get; set; }
        public long? AudioDsoDriftMhz { get; set; }
        public string AudioGuestPcmParams { get; set; } = "N/A";
        public string AudioGuestPcmState { get; set; } = "N/A";
        public int AudioErrorCount { get; set; }
        public string AudioLastError { get; set; } = "无";
        public string AudioUnderrunStatus { get; set; } = "N/A（未开启 audio_diag_trace 或音频流尚未启动）";
    }

    public class LogEntry
    {
        public DateTime Timestamp { get; set; }
        public string Level { get; set; } = "INFO"; // INFO | WARN | ERROR
        public string Source { get; set; } = "Manager";
        public string Message { get; set; } = "";
    }

    public class SecurityCheckItem
    {
        public string Name { get; set; } = "";
        public bool Passed { get; set; }
        public bool Blocking { get; set; }
        public string Detail { get; set; } = "";
        public string Advice { get; set; } = "";
    }

    public class SecurityCheckReport
    {
        public DateTime CheckedAt { get; set; } = DateTime.Now;
        public bool AllBlockingPassed { get; set; }
        public List<SecurityCheckItem> Items { get; set; } = new List<SecurityCheckItem>();
        public List<string> WatchdogDumps { get; set; } = new List<string>();
        public List<string> StopLocks { get; set; } = new List<string>();
        public List<string> AbnormalExitHistory { get; set; } = new List<string>();
    }

    public class DiskStatusInfo
    {
        public string DiskPath { get; set; } = "";
        public bool Exists { get; set; }
        public bool IsDecoupledSharedDisk { get; set; }
        public string DiskSourceLabel { get; set; } = "版本独立目录";
        public double ActualGiB { get; set; }
        public double VirtualGiB { get; set; }
        public double HostFreeGiB { get; set; }
        public bool CompareVerified { get; set; }
        public string CheckSummary { get; set; } = "未检查";
        public string BaselineDiskPath { get; set; } = "";
        public bool BaselineExists { get; set; }
        public bool HasActiveWriteLock { get; set; }
        public string WriteLockInfo { get; set; } = "";
        public List<SharedDiskEntry> PoolDisks { get; set; } = new List<SharedDiskEntry>();
        public List<string> Snapshots { get; set; } = new List<string>();
    }

    public class PortStatusItem
    {
        public string ServiceName { get; set; } = "";
        public string Protocol { get; set; } = "TCP";
        public int Port { get; set; }
        public bool Listening { get; set; }
        public string StatusNote { get; set; } = "";
    }

    public class GlobalProxyLiveStatus
    {
        public bool Supported { get; set; }
        public bool Enabled { get; set; }
        public bool NetworkEnabled { get; set; }
        public bool VmRunning { get; set; }
        public bool GatewayRunning { get; set; }
        public bool QemuConnected { get; set; }
        public string State { get; set; } = "disabled"; // disabled | connected | blocked_proxy_down | ready_connected | ready_proxy_down | unsupported
        public string StatusBadge { get; set; } = "已关闭";
        public string Detail { get; set; } = "";
        public string ActiveProxy { get; set; } = "";
        public string ActiveProxyName { get; set; } = "";
        public long ActiveTcp { get; set; }
        public long ActiveUdp { get; set; }
        public long TotalDns { get; set; }
        public long BlockedTotal { get; set; }
    }

    public class NetworkDiagnosticReport
    {
        public DateTime CheckedAt { get; set; } = DateTime.Now;
        public bool NetworkEnabled { get; set; }
        public GlobalProxyLiveStatus GlobalProxyStatus { get; set; } = new GlobalProxyLiveStatus();
        public string NicModel { get; set; } = "";
        public string MacAddress { get; set; } = "";
        public string ExpectedGuestIp { get; set; } = "10.0.2.15 (QEMU SLIRP DHCP)";
        public string ExpectedGateway { get; set; } = "10.0.2.2 (宿主环回映射)";
        public string ExpectedDns { get; set; } = "10.0.2.3 (QEMU SLIRP DNS)";
        public string ActualGuestIp { get; set; } = "不可用（需在真实 macOS 客体运行 svnet-check.sh 或连接客体代理）";
        public bool ProxyReachable { get; set; }
        public string ProxyEndpoint { get; set; } = "";
        public List<PortStatusItem> Services { get; set; } = new List<PortStatusItem>();
    }

    public class TransferTaskModel
    {
        public string TaskId { get; set; } = "";
        public string State { get; set; } = "";
        public string TargetDir { get; set; } = "desktop";
        public List<string> RootNames { get; set; } = new List<string>();
        public int TotalFiles { get; set; }
        public int FilesCompleted { get; set; }
        public long TotalBytes { get; set; }
        public long BytesTransferred { get; set; }
        public double Percent { get; set; }
        public string CurrentFile { get; set; } = "";
        public double SpeedBps { get; set; }
        public double? EtaSeconds { get; set; }
        public List<string> SavedPaths { get; set; } = new List<string>();
        public string DestinationDir { get; set; } = "";
        public string ErrorCode { get; set; } = "";
        public string ErrorMessage { get; set; } = "";
    }
}
