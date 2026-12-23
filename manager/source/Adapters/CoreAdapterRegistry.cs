using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SVMetalManager.Models;
using SVMetalManager.Services;

namespace SVMetalManager.Adapters
{
    public class SVMetalCoreAdapter : ICoreAdapter
    {
        public CoreVersionRuntime Runtime { get; }
        private readonly ManagerLogger _logger;

        public SVMetalCoreAdapter(CoreVersionRuntime runtime, ManagerLogger logger)
        {
            Runtime = runtime;
            _logger = logger;
        }

        public VmProfile ReadProfile()
        {
            var prof = new VmProfile();

            // Read static CPU/Memory from args.json if present (read-only reflection of Core config)
            string argsPath = Path.Combine(Runtime.TiOutputPath, "args.json");
            if (File.Exists(argsPath))
            {
                try
                {
                    string raw = File.ReadAllText(argsPath, Encoding.UTF8);
                    var mMem = Regex.Match(raw, @"""(\d+)M""");
                    if (mMem.Success && int.TryParse(mMem.Groups[1].Value, out int mib) && mib >= 4096)
                        prof.MemoryMiB = mib;
                    var mSmp = Regex.Match(raw, @"cores=(\d+)");
                    if (mSmp.Success && int.TryParse(mSmp.Groups[1].Value, out int cores) && cores >= 1)
                        prof.CpuCores = cores;
                }
                catch { }
            }

            string profPath = Path.Combine(Runtime.TiOutputPath, "profile.json");
            if (!File.Exists(profPath)) return prof;

            var d = JsonHelper.ReadDictFile(profPath);
            prof.GuestMode = JsonHelper.GetStr(d, "guest_mode", "1280x720");
            prof.GuestScale = JsonHelper.GetInt(d, "guest_scale", 1);
            prof.RefreshHz = JsonHelper.GetInt(d, "refresh_hz", 60);
            prof.WindowMode = JsonHelper.GetStr(d, "window_mode", "windowed");
            prof.DisplayPreset = JsonHelper.GetStr(d, "display_preset", "safe-720p60");
            prof.DiskPath = JsonHelper.GetStr(d, "disk_path", "");
            prof.ResizeDebounceMs = JsonHelper.GetInt(d, "resize_debounce_ms", 40);
            prof.HostSwapchainMaxWidth = JsonHelper.GetInt(d, "host_swapchain_max_width", 4096);
            prof.HostSwapchainMaxHeight = JsonHelper.GetInt(d, "host_swapchain_max_height", 2560);
            prof.Clipboard = JsonHelper.GetBool(d, "clipboard", false);
            prof.Network = JsonHelper.GetBool(d, "network", false);
            prof.GlobalProxy = JsonHelper.GetBool(d, "global_proxy", false);
            prof.GlobalProxyAddr = JsonHelper.GetStr(d, "global_proxy_addr", "");
            prof.NicModel = JsonHelper.GetStr(d, "nic_model", "virtio-net-pci");
            prof.Mac = JsonHelper.GetStr(d, "mac", "52:54:00:aa:bb:cc");
            prof.ToolsIso = JsonHelper.GetBool(d, "tools_iso", false);
            prof.Audio = JsonHelper.GetBool(d, "audio", false);
            prof.AudioBackend = JsonHelper.GetStr(d, "audio_backend", "dsound");
            prof.AudioDevice = JsonHelper.GetStr(d, "audio_device", "virtio-sound");
            prof.AudioProfile = JsonHelper.GetStr(d, "audio_profile", "studio");
            prof.AudioFormat = JsonHelper.GetStr(d, "audio_format", "auto");
            prof.AudioSampleRate = JsonHelper.GetInt(d, "audio_sample_rate", 48000);
            prof.AudioAutoSampleRate = JsonHelper.GetBool(d, "audio_auto_sample_rate", false);
            prof.AudioBufferSamples = JsonHelper.GetInt(d, "audio_buffer_samples", 512);
            prof.AudioInput = JsonHelper.GetBool(d, "audio_input", false);
            prof.AudioDiagTrace = JsonHelper.GetBool(d, "audio_diag_trace", true);
            prof.QemuPriority = JsonHelper.GetStr(d, "qemu_priority", "above_normal");
            prof.Midi = JsonHelper.GetBool(d, "midi", false);
            prof.MidiPort = JsonHelper.GetInt(d, "midi_port", 5004);
            prof.FileShare = JsonHelper.GetBool(d, "file_share", false);
            prof.FileSharePort = JsonHelper.GetInt(d, "file_share_port", 18080);
            prof.DragDrop = JsonHelper.GetBool(d, "drag_drop", false);
            prof.DropTarget = JsonHelper.GetStr(d, "drop_target", "desktop");
            prof.DropPort = JsonHelper.GetInt(d, "drop_port", 18090);
            prof.DropUi = JsonHelper.GetBool(d, "drop_ui", true);
            prof.GuestAgent = JsonHelper.GetBool(d, "guest_agent", false);
            prof.GuestHubPort = JsonHelper.GetInt(d, "guest_hub_port", 18095);
            prof.UsbPassthrough = JsonHelper.GetBool(d, "usb_passthrough", false);
            prof.UsbWhitelist = JsonHelper.GetStrList(d, "usb_whitelist");
            return prof;
        }

        public void SaveProfile(VmProfile p)
        {
            if (Runtime.Manifest.IsReadOnlyBaseline || !Runtime.Manifest.AllowEditConfig)
                throw new InvalidOperationException($"版本 {Runtime.Manifest.Id} 为只读冻结基线，严禁修改配置。");

            var caps = Runtime.Manifest.Capabilities;
            string sp = Path.Combine(Runtime.TiOutputPath, "Switch-Profile.ps1");
            if (!File.Exists(sp))
                throw new FileNotFoundException("未找到 Switch-Profile.ps1", sp);

            string spText = "";
            try { spText = File.ReadAllText(sp, Encoding.UTF8); } catch { }

            var args = new List<string>
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $"\"{sp}\""
            };
            if (caps.HighResolution)
            {
                args.Add("-Resolution"); args.Add(p.GuestMode);
                int scale = (p.GuestMode == "2560x1440" || p.GuestMode == "2560x1600") ? p.GuestScale : 1;
                args.Add("-Scale"); args.Add(scale.ToString());
                args.Add("-DebounceMs"); args.Add(Math.Max(0, Math.Min(500, p.ResizeDebounceMs)).ToString());
            }
            if (caps.HighRefresh120 && spText.Contains("$RefreshHz"))
            {
                args.Add("-RefreshHz"); args.Add((p.RefreshHz == 120 ? 120 : 60).ToString());
            }
            if (spText.Contains("$WindowMode") && !string.IsNullOrEmpty(p.WindowMode))
            {
                args.Add("-WindowMode"); args.Add(p.WindowMode == "fullscreen" ? "fullscreen" : "windowed");
            }
            if (caps.DecoupledDisk && spText.Contains("$DiskPath") && !string.IsNullOrEmpty(p.DiskPath))
            {
                args.Add("-DiskPath"); args.Add($"\"{p.DiskPath}\"");
            }
            if (caps.Clipboard) { args.Add("-Clipboard"); args.Add(p.Clipboard ? "on" : "off"); }
            if (caps.Network)
            {
                args.Add("-Network"); args.Add(p.Network ? "on" : "off");
                if (caps.GlobalProxy && spText.Contains("$GlobalProxy"))
                {
                    args.Add("-GlobalProxy"); args.Add(p.GlobalProxy ? "on" : "off");
                }
                args.Add("-NicModel"); args.Add(p.NicModel);
            }
            if (caps.ToolsIso) { args.Add("-ToolsIso"); args.Add(p.ToolsIso ? "on" : "off"); }
            if (caps.AudioSwitch)
            {
                args.Add("-Audio"); args.Add(p.Audio ? "on" : "off");
                args.Add("-AudioBackend"); args.Add(p.AudioBackend);
                args.Add("-AudioDevice"); args.Add(p.AudioDevice);
                args.Add("-AudioProfile"); args.Add(p.AudioProfile);
                if (spText.Contains("$AudioFormat"))
                {
                    args.Add("-AudioFormat"); args.Add(string.IsNullOrEmpty(p.AudioFormat) ? "auto" : p.AudioFormat);
                }
                if (spText.Contains("$AudioAutoRate"))
                {
                    args.Add("-AudioAutoRate"); args.Add(p.AudioAutoSampleRate ? "on" : "off");
                }
                if (spText.Contains("$QemuPriority"))
                {
                    args.Add("-QemuPriority"); args.Add(string.IsNullOrEmpty(p.QemuPriority) ? "above_normal" : p.QemuPriority);
                }
                args.Add("-AudioRate"); args.Add(p.AudioSampleRate.ToString());
                args.Add("-AudioBuffer"); args.Add(p.AudioBufferSamples.ToString());
                if (spText.Contains("$AudioInput"))
                {
                    args.Add("-AudioInput"); args.Add(p.AudioInput ? "on" : "off");
                }
                if (spText.Contains("$AudioDiagTrace"))
                {
                    args.Add("-AudioDiagTrace"); args.Add(p.AudioDiagTrace ? "on" : "off");
                }
            }
            if (caps.Midi)
            {
                args.Add("-Midi"); args.Add(p.Midi ? "on" : "off");
                args.Add("-MidiPort"); args.Add(p.MidiPort.ToString());
            }
            if (caps.FileShare)
            {
                args.Add("-FileShare"); args.Add(p.FileShare ? "on" : "off");
                args.Add("-FileSharePort"); args.Add(p.FileSharePort.ToString());
            }
            if (caps.DragDrop)
            {
                args.Add("-DragDrop"); args.Add(p.DragDrop ? "on" : "off");
                args.Add("-DropTarget"); args.Add(p.DropTarget);
                args.Add("-DropPort"); args.Add(p.DropPort.ToString());
                args.Add("-DropUi"); args.Add(p.DropUi ? "on" : "off");
            }
            if (caps.GuestAgent && spText.Contains("$GuestAgent"))
            {
                args.Add("-GuestAgent"); args.Add(p.GuestAgent ? "on" : "off");
                if (p.GuestHubPort >= 1024 && p.GuestHubPort <= 65535)
                {
                    args.Add("-GuestHubPort"); args.Add(p.GuestHubPort.ToString());
                }
            }
            if (caps.UsbPassthrough)
            {
                if (p.UsbWhitelist == null || p.UsbWhitelist.Count == 0)
                {
                    args.Add("-UsbWhitelist"); args.Add("clear");
                    args.Add("-UsbPassthrough"); args.Add("off");
                }
                else
                {
                    args.Add("-UsbWhitelist"); args.Add(string.Join(",", p.UsbWhitelist));
                    args.Add("-UsbPassthrough"); args.Add(p.UsbPassthrough ? "on" : "off");
                }
            }

            RunPowerShellHidden(string.Join(" ", args), Runtime.TiOutputPath);
            _logger.Info("Adapter", $"已通过 Switch-Profile.ps1 保存 {Runtime.Manifest.Id} 配置（mode={p.GuestMode}@{p.RefreshHz}Hz/{p.WindowMode}, net={p.Network}, global_proxy={p.GlobalProxy}, audio={p.Audio}/{p.AudioProfile}, drag_drop={p.DragDrop}, guest_agent={p.GuestAgent}）");
        }

        public void SetGlobalProxy(bool enabled)
        {
            if (Runtime.Manifest.IsReadOnlyBaseline || !Runtime.Manifest.AllowEditConfig)
                throw new InvalidOperationException($"版本 {Runtime.Manifest.Id} 为只读冻结基线，严禁修改配置。");
            if (!Runtime.Manifest.Capabilities.GlobalProxy)
                throw new InvalidOperationException($"当前 Core 版本 {Runtime.Manifest.Id} 不支持全局透明代理，请切换至 Core v0.8.3+。");
            string sp = Path.Combine(Runtime.TiOutputPath, "Switch-Profile.ps1");
            if (!File.Exists(sp))
                throw new FileNotFoundException("未找到 Switch-Profile.ps1", sp);
            RunPowerShellHidden($"-NoProfile -ExecutionPolicy Bypass -File \"{sp}\" -GlobalProxy {(enabled ? "on" : "off")}", Runtime.TiOutputPath);
            _logger.Info("Adapter", $"已切换 {Runtime.Manifest.Id} 全局透明代理开关 -> {(enabled ? "开启" : "关闭")}");
        }

        public void SetAudioInput(bool enabled)
        {
            if (Runtime.Manifest.IsReadOnlyBaseline || !Runtime.Manifest.AllowEditConfig)
                throw new InvalidOperationException($"版本 {Runtime.Manifest.Id} 为只读冻结基线，严禁修改配置。");
            if (!Runtime.Manifest.Capabilities.AudioSwitch)
                throw new InvalidOperationException($"当前 Core 版本 {Runtime.Manifest.Id} 不支持音频输入开关。");
            string sp = Path.Combine(Runtime.TiOutputPath, "Switch-Profile.ps1");
            if (!File.Exists(sp))
                throw new FileNotFoundException("未找到 Switch-Profile.ps1", sp);
            RunPowerShellHidden($"-NoProfile -ExecutionPolicy Bypass -File \"{sp}\" -AudioInput {(enabled ? "on" : "off")}", Runtime.TiOutputPath);
            _logger.Info("Adapter", $"已切换 {Runtime.Manifest.Id} 麦克风输入开关 -> {(enabled ? "开启" : "关闭")}");
        }

        public void ResetToSafe720p()
        {
            if (Runtime.Manifest.IsReadOnlyBaseline || !Runtime.Manifest.AllowEditConfig)
                throw new InvalidOperationException($"版本 {Runtime.Manifest.Id} 为只读冻结基线，严禁修改。");
            string sp = Path.Combine(Runtime.TiOutputPath, "Switch-Profile.ps1");
            RunPowerShellHidden($"-NoProfile -ExecutionPolicy Bypass -File \"{sp}\" -Reset720p", Runtime.TiOutputPath);
            _logger.Info("Adapter", $"已重置 {Runtime.Manifest.Id} 为最小安全 720p 60Hz 回退配置");
        }

        public List<string> ListRunDirs()
        {
            string runsDir = Path.Combine(Runtime.TiWorkPath, "runs");
            if (!Directory.Exists(runsDir)) return new List<string>();
            return Directory.GetDirectories(runsDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public string GetLatestRunDir() => ListRunDirs().FirstOrDefault() ?? "";

        public string GetLatestGuardCsv()
        {
            if (!Directory.Exists(Runtime.TiWorkPath)) return "";
            var f = new DirectoryInfo(Runtime.TiWorkPath).GetFiles("guard-*.csv")
                .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
            return f != null ? f.FullName : "";
        }

        private static void RunPowerShellHidden(string argLine, string cwd)
        {
            string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
            var psi = new ProcessStartInfo(ps, argLine)
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var proc = Process.Start(psi))
            {
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(15000);
                if (proc.ExitCode != 0)
                {
                    string err = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                    throw new InvalidOperationException($"Switch-Profile.ps1 失败 (exit {proc.ExitCode}): {err.Trim()}");
                }
            }
        }
    }

    public class CoreAdapterRegistry
    {
        private readonly string _svmetalRoot;
        private readonly string _adaptersDir;
        private readonly ManagerLogger _logger;

        public CoreAdapterRegistry(string svmetalRoot, string adaptersDir, ManagerLogger logger)
        {
            _svmetalRoot = svmetalRoot;
            _adaptersDir = adaptersDir;
            _logger = logger;
        }

        private string ResolveUnifiedDailyDiskPath()
        {
            string regPath = Path.Combine(_svmetalRoot, @"disks\disks.json");
            if (File.Exists(regPath))
            {
                try
                {
                    var d = JsonHelper.ReadDictFile(regPath);
                    string activeId = JsonHelper.GetStr(d, "activeDailyDiskId", JsonHelper.GetStr(d, "active_daily_disk_id", "daily-macos"));
                    if (d.TryGetValue("disks", out object rawObj) && rawObj is System.Collections.IEnumerable list)
                    {
                        foreach (var item in list)
                        {
                            if (item is Dictionary<string, object> rawDict)
                            {
                                var ed = new Dictionary<string, object>(rawDict, StringComparer.OrdinalIgnoreCase);
                                if (string.Equals(JsonHelper.GetStr(ed, "id"), activeId, StringComparison.OrdinalIgnoreCase))
                                {
                                    string p = JsonHelper.GetStr(ed, "path");
                                    if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
                                }
                            }
                        }
                    }
                }
                catch { }
            }
            string genericDaily = Path.Combine(_svmetalRoot, @"disks\macOS-Daily.qcow2");
            if (File.Exists(genericDaily)) return genericDaily;
            string defaultDaily = Path.Combine(_svmetalRoot, @"disks\Tahoe-Daily.qcow2");
            return File.Exists(defaultDaily) ? defaultDaily : "";
        }

        public List<ICoreAdapter> DiscoverAll()
        {
            var result = new List<ICoreAdapter>();
            if (!Directory.Exists(_adaptersDir)) return result;
            string sharedDaily = ResolveUnifiedDailyDiskPath();

            foreach (string file in Directory.GetFiles(_adaptersDir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var d = JsonHelper.ReadDictFile(file);
                    var capsDict = JsonHelper.GetSubDict(d, "capabilities");
                    var manifest = new CoreAdapterManifest
                    {
                        Id = JsonHelper.GetStr(d, "id"),
                        DisplayName = JsonHelper.GetStr(d, "displayName"),
                        Version = JsonHelper.GetStr(d, "version"),
                        ReleaseDate = JsonHelper.GetStr(d, "releaseDate"),
                        RelativeRoot = JsonHelper.GetStr(d, "relativeRoot"),
                        TiOutputRel = JsonHelper.GetStr(d, "tiOutputRel", "scripts"),
                        TiWorkRel = JsonHelper.GetStr(d, "tiWorkRel", "work"),
                        ToolsIsoRel = JsonHelper.GetStr(d, "toolsIsoRel", ""),
                        SharedDirRel = JsonHelper.GetStr(d, "sharedDirRel", "shared"),
                        TransferScriptRel = JsonHelper.GetStr(d, "transferScriptRel", ""),
                        IsReadOnlyBaseline = JsonHelper.GetBool(d, "isReadOnlyBaseline", false),
                        AllowLaunch = JsonHelper.GetBool(d, "allowLaunch", true),
                        AllowEditConfig = JsonHelper.GetBool(d, "allowEditConfig", true),
                        AcceptanceStatus = JsonHelper.GetStr(d, "acceptanceStatus", ""),
                        MacosVersion = JsonHelper.GetStr(d, "macosVersion", "macOS Tahoe 26.7.4"),
                        Features = JsonHelper.GetStrList(d, "features"),
                        Capabilities = new CoreCapabilities
                        {
                            WindowScaling = JsonHelper.GetBool(capsDict, "windowScaling"),
                            HighResolution = JsonHelper.GetBool(capsDict, "highResolution"),
                            HighRefresh120 = JsonHelper.GetBool(capsDict, "highRefresh120"),
                            DecoupledDisk = JsonHelper.GetBool(capsDict, "decoupledDisk"),
                            GuestAgent = JsonHelper.GetBool(capsDict, "guestAgent"),
                            Clipboard = JsonHelper.GetBool(capsDict, "clipboard"),
                            Network = JsonHelper.GetBool(capsDict, "network"),
                            GlobalProxy = JsonHelper.GetBool(capsDict, "globalProxy"),
                            ToolsIso = JsonHelper.GetBool(capsDict, "toolsIso"),
                            AudioSwitch = JsonHelper.GetBool(capsDict, "audioSwitch"),
                            Midi = JsonHelper.GetBool(capsDict, "midi"),
                            FileShare = JsonHelper.GetBool(capsDict, "fileShare"),
                            DragDrop = JsonHelper.GetBool(capsDict, "dragDrop"),
                            UsbPassthrough = JsonHelper.GetBool(capsDict, "usbPassthrough"),
                            DynamicCpuMem = JsonHelper.GetBool(capsDict, "dynamicCpuMem")
                        }
                    };

                    string root = Path.Combine(_svmetalRoot, manifest.RelativeRoot);
                    string tiOut = Path.Combine(root, manifest.TiOutputRel);
                    string tiWork = Path.Combine(root, manifest.TiWorkRel);
                    string localGeneric = Path.Combine(tiWork, @"instance\macOS-Daily.qcow2");
                    string localLegacy = Path.Combine(tiWork, @"instance\Tahoe-5060Ti.qcow2");
                    string localDisk = File.Exists(localGeneric) ? localGeneric : (File.Exists(localLegacy) ? localLegacy : localGeneric);
                    string disk = localDisk;
                    bool isDecoupled = false;
                    string diskLabel = manifest.IsReadOnlyBaseline ? "冻结只读基线磁盘" : "版本独立目录";

                    // Resolve decoupled disk for compatible non-baseline Cores (profile.disk_path -> unified daily disk -> local)
                    if (!manifest.IsReadOnlyBaseline && manifest.Capabilities.DecoupledDisk)
                    {
                        string profPath = Path.Combine(tiOut, "profile.json");
                        string customDisk = "";
                        if (File.Exists(profPath))
                        {
                            var pd = JsonHelper.ReadDictFile(profPath);
                            customDisk = JsonHelper.GetStr(pd, "disk_path", "");
                        }
                        if (!string.IsNullOrEmpty(customDisk) && File.Exists(customDisk))
                        {
                            disk = customDisk;
                            isDecoupled = true;
                            diskLabel = "统一日用解耦磁盘 (profile.disk_path)";
                        }
                        else if (!string.IsNullOrEmpty(sharedDaily) && File.Exists(sharedDaily))
                        {
                            disk = sharedDaily;
                            isDecoupled = true;
                            diskLabel = $"统一日用解耦磁盘 (disks\\{Path.GetFileName(sharedDaily)})";
                        }
                    }

                    string stopPath = Path.Combine(tiWork, "STOP.txt");
                    string manifestPath = Path.Combine(tiOut, "manifest.txt");

                    bool installed = Directory.Exists(tiOut) && Directory.Exists(tiWork);
                    int entryCount = 0;
                    bool intact = false;
                    string summary = "未安装（预留适配器模板）";
                    if (installed)
                    {
                        if (File.Exists(manifestPath))
                        {
                            var lines = File.ReadAllLines(manifestPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
                            entryCount = lines.Count;
                            int missing = 0;
                            foreach (var line in lines)
                            {
                                var parts = line.Split(new[] { ' ' }, 2);
                                if (parts.Length < 2) continue;
                                string p = Path.IsPathRooted(parts[1])
                                    ? parts[1]
                                    : (File.Exists(Path.Combine(root, parts[1])) ? Path.Combine(root, parts[1]) : Path.Combine(tiWork, parts[1]));
                                if (!File.Exists(p)) missing++;
                            }
                            intact = missing == 0 && entryCount > 0;
                            summary = intact ? $"清单完好 ({entryCount} 项)" : $"缺失 {missing}/{entryCount} 项";
                        }
                        else
                        {
                            summary = "缺少 manifest.txt";
                        }
                    }

                    bool hasStop = File.Exists(stopPath);
                    string stopReason = hasStop ? File.ReadAllText(stopPath, Encoding.UTF8).Trim() : "";

                    var rt = new CoreVersionRuntime
                    {
                        Manifest = manifest,
                        RootPath = root,
                        TiOutputPath = tiOut,
                        TiWorkPath = tiWork,
                        DiskPath = disk,
                        IsDecoupledDisk = isDecoupled,
                        DiskSourceLabel = diskLabel,
                        SharedDirPath = Path.Combine(root, manifest.SharedDirRel),
                        ToolsIsoPath = string.IsNullOrEmpty(manifest.ToolsIsoRel) ? "" : Path.Combine(root, manifest.ToolsIsoRel),
                        IsInstalled = installed,
                        DiskReady = File.Exists(disk),
                        HasStopLock = hasStop,
                        StopLockReason = stopReason,
                        ManifestEntryCount = entryCount,
                        ManifestIntact = intact,
                        IntegritySummary = summary
                    };
                    result.Add(new SVMetalCoreAdapter(rt, _logger));
                }
                catch (Exception ex)
                {
                    _logger.Warn("AdapterRegistry", $"读取适配器 {Path.GetFileName(file)} 失败: {ex.Message}");
                }
            }
            return result;
        }
    }
}
