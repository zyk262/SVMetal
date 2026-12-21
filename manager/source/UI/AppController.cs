using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SVMetalManager.Adapters;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.UI
{
    public class AppController : IDisposable
    {
        public string ManagerRoot { get; }
        public string ConfigPath { get; }
        public ManagerConfig Config { get; }
        public ManagerLogger Logger { get; }
        public CoreAdapterRegistry Registry { get; }
        public List<ICoreAdapter> Adapters { get; private set; } = new List<ICoreAdapter>();
        public ICoreAdapter ActiveAdapter { get; private set; }

        public SecurityService Security { get; }
        public GuestHubService GuestHub { get; }
        public TelemetryService Telemetry { get; }
        public VmLifecycleService Lifecycle { get; }
        public LogCenterService LogCenter { get; }
        public DiskManagerService DiskManager { get; }
        public NetworkService Network { get; }
        public TransferCenterService Transfer { get; }

        public event Action ActiveCoreChanged;

        public AppController(string managerRoot = null, bool startGuestHub = true)
        {
            ManagerRoot = managerRoot ?? ResolveManagerRoot();
            ConfigPath = Path.Combine(ManagerRoot, @"configs\manager.json");
            Config = LoadConfig(ConfigPath, ManagerRoot);

            Logger = new ManagerLogger(Path.Combine(ManagerRoot, "logs"));
            Logger.Info("Manager", $"SVMetal Manager v{Config.ManagerVersion} 启动 (ManagerRoot={ManagerRoot})");

            Registry = new CoreAdapterRegistry(Config.SvmetalRoot, Path.Combine(ManagerRoot, "adapters"), Logger);
            Security = new SecurityService(Config, Logger);
            GuestHub = new GuestHubService(ManagerRoot, Config, Logger, () => ActiveAdapter);
            Telemetry = new TelemetryService(Config, Logger, () => ActiveAdapter, () => GuestHub);
            Lifecycle = new VmLifecycleService(Logger, Security, Telemetry);
            LogCenter = new LogCenterService(Logger, Path.Combine(ManagerRoot, "logs"));
            DiskManager = new DiskManagerService(Config.SvmetalRoot, Logger);
            Network = new NetworkService(Config, Logger);
            Transfer = new TransferCenterService(Logger);

            RefreshAdapters();
            if (startGuestHub)
            {
                GuestHub.Start();
            }
            Lifecycle.ReconcileState(ActiveAdapter);
        }

        private static string ResolveManagerRoot()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            var dir = new DirectoryInfo(exeDir);
            for (int i = 0; i < 4 && dir != null; i++)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "adapters")) &&
                    Directory.Exists(Path.Combine(dir.FullName, "configs")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            string fallback = Path.GetFullPath(Path.Combine(exeDir, @"..\.."));
            return Directory.Exists(Path.Combine(fallback, "adapters")) ? fallback : exeDir;
        }

        private static string ResolveSvmetalRoot(string managerRoot)
        {
            var parent = Directory.GetParent(managerRoot);
            return parent != null ? parent.FullName : managerRoot;
        }

        private static ManagerConfig LoadConfig(string path, string managerRoot)
        {
            var cfg = new ManagerConfig();
            cfg.SvmetalRoot = ResolveSvmetalRoot(managerRoot);
            if (!File.Exists(path)) return cfg;
            var d = JsonHelper.ReadDictFile(path);
            // Always stamp running Manager release version 0.2.4 while preserving all user settings
            cfg.ManagerVersion = "0.2.4";
            string configuredRoot = JsonHelper.GetStr(d, "svmetalRoot", "");
            cfg.SvmetalRoot = !string.IsNullOrWhiteSpace(configuredRoot) && Directory.Exists(configuredRoot)
                ? configuredRoot
                : ResolveSvmetalRoot(managerRoot);
            cfg.SelectedCoreId = JsonHelper.GetStr(d, "selectedCoreId", "v0.8.2");
            cfg.Theme = JsonHelper.GetStr(d, "theme", "Dark");
            cfg.TelemetryIntervalMs = Math.Max(500, JsonHelper.GetInt(d, "telemetryIntervalMs", 1000));
            cfg.MinimizeToTrayOnClose = JsonHelper.GetBool(d, "minimizeToTrayOnClose", true);
            cfg.ProxyHost = JsonHelper.GetStr(d, "proxyHost", "127.0.0.1");
            cfg.ProxyPort = JsonHelper.GetInt(d, "proxyPort", 0);
            cfg.ProxyAutoDetect = JsonHelper.GetBool(d, "proxyAutoDetect", false);
            cfg.LastPreset = JsonHelper.GetStr(d, "lastPreset", "SafeMode");
            cfg.AllowedGpuUuid = JsonHelper.GetStr(d, "allowedGpuUuid", cfg.AllowedGpuUuid);
            cfg.AllowedGpuName = JsonHelper.GetStr(d, "allowedGpuName", cfg.AllowedGpuName);
            cfg.AllowedGpuPciId = JsonHelper.GetStr(d, "allowedGpuPciId", cfg.AllowedGpuPciId);

            cfg.GuestHubPort = JsonHelper.GetInt(d, "guestHubPort", 18095);
            cfg.GuestPairingEnabled = JsonHelper.GetBool(d, "guestPairingEnabled", true);
            cfg.GuestAutoStart = JsonHelper.GetBool(d, "guestAutoStart", true);
            cfg.GuestWantClipboard = JsonHelper.GetBool(d, "guestWantClipboard", true);
            cfg.GuestWantDragDrop = JsonHelper.GetBool(d, "guestWantDragDrop", true);
            cfg.GuestWantProxy = JsonHelper.GetBool(d, "guestWantProxy", false);
            cfg.GuestWantFileShare = JsonHelper.GetBool(d, "guestWantFileShare", false);
            cfg.GuestWantMidi = JsonHelper.GetBool(d, "guestWantMidi", false);
            cfg.GuestWantTelemetry = JsonHelper.GetBool(d, "guestWantTelemetry", true);
            return cfg;
        }

        public void SaveConfig()
        {
            JsonHelper.WriteJsonFile(ConfigPath, new Dictionary<string, object>
            {
                ["managerVersion"] = Config.ManagerVersion,
                ["svmetalRoot"] = Config.SvmetalRoot,
                ["selectedCoreId"] = Config.SelectedCoreId,
                ["theme"] = Config.Theme,
                ["telemetryIntervalMs"] = Config.TelemetryIntervalMs,
                ["minimizeToTrayOnClose"] = Config.MinimizeToTrayOnClose,
                ["proxyHost"] = Config.ProxyHost,
                ["proxyPort"] = Config.ProxyPort,
                ["proxyAutoDetect"] = Config.ProxyAutoDetect,
                ["lastPreset"] = Config.LastPreset,
                ["allowedGpuUuid"] = Config.AllowedGpuUuid,
                ["allowedGpuName"] = Config.AllowedGpuName,
                ["allowedGpuPciId"] = Config.AllowedGpuPciId,
                ["guestHubPort"] = Config.GuestHubPort,
                ["guestPairingEnabled"] = Config.GuestPairingEnabled,
                ["guestAutoStart"] = Config.GuestAutoStart,
                ["guestWantClipboard"] = Config.GuestWantClipboard,
                ["guestWantDragDrop"] = Config.GuestWantDragDrop,
                ["guestWantProxy"] = Config.GuestWantProxy,
                ["guestWantFileShare"] = Config.GuestWantFileShare,
                ["guestWantMidi"] = Config.GuestWantMidi,
                ["guestWantTelemetry"] = Config.GuestWantTelemetry
            });
            Logger.Info("Config", "已保存管理器配置文件 manager.json");
        }

        public void RefreshAdapters()
        {
            Adapters = Registry.DiscoverAll();
            ActiveAdapter = Adapters.FirstOrDefault(a => string.Equals(a.Runtime.Manifest.Id, Config.SelectedCoreId, StringComparison.OrdinalIgnoreCase))
                         ?? Adapters.FirstOrDefault(a => a.Runtime.IsInstalled && a.Runtime.Manifest.AllowLaunch)
                         ?? Adapters.FirstOrDefault();
            if (ActiveAdapter != null)
            {
                Config.SelectedCoreId = ActiveAdapter.Runtime.Manifest.Id;
                Lifecycle.ReconcileState(ActiveAdapter);
            }
        }

        public (bool ok, string message) SwitchCoreVersion(string coreId)
        {
            if (DiskManagerService.IsAnyQemuRunning())
                return (false, "虚拟机正在运行，请先正常关机后再切换 Core 版本。");
            var target = Adapters.FirstOrDefault(a => string.Equals(a.Runtime.Manifest.Id, coreId, StringComparison.OrdinalIgnoreCase));
            if (target == null) return (false, $"未找到适配器: {coreId}");
            if (!target.Runtime.IsInstalled) return (false, $"版本 {coreId} 尚未安装（当前仅作预留适配器模板）。");

            ActiveAdapter = target;
            Config.SelectedCoreId = coreId;
            SaveConfig();
            Lifecycle.ReconcileState(ActiveAdapter);
            ActiveCoreChanged?.Invoke();
            Logger.Info("Version", $"已切换当前 Core 版本 -> {coreId}");
            return (true, $"已切换至 {target.Runtime.Manifest.DisplayName}");
        }

        public void Dispose()
        {
            Telemetry?.Dispose();
            GuestHub?.Dispose();
            Transfer?.Dispose();
            Logger?.Info("Manager", "SVMetal Manager 正常关闭（不会终止正在运行的虚拟机或独立管理员安全监控）");
        }
    }
}
