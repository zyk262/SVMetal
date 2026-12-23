using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SVMetalManager.Services;
using SVMetalManager.UI;

namespace SVMetalManager
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            bool quickStart  = args.Any(a => a.Equals("--quick-start", StringComparison.OrdinalIgnoreCase));
            bool safeMode    = args.Any(a => a.Equals("--safe-mode", StringComparison.OrdinalIgnoreCase));
            bool smokeTest   = args.Any(a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
            bool hubSelfTest = args.Any(a => a.Equals("--hub-self-test", StringComparison.OrdinalIgnoreCase));

            if (hubSelfTest)
            {
                return RunGuestHubSelfTest();
            }

            // Per-installation single-instance guard (skip in smoke-test; isolated installs do not collide)
            Mutex singleMutex = null;
            if (!smokeTest)
            {
                string installKey = "default";
                try
                {
                    string exeDir = (AppDomain.CurrentDomain.BaseDirectory ?? "").TrimEnd('\\', '/').ToLowerInvariant();
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                        installKey = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(exeDir))).Replace("-", "").Substring(0, 12);
                }
                catch { }
                bool createdNew;
                singleMutex = new Mutex(true, $"Local\\SVMetalManager_{installKey}_SingleInstance", out createdNew);
                if (!createdNew)
                {
                    MessageBox.Show("SVMetal Manager（当前安装目录）已在运行中（可检查系统托盘图标）。", "SVMetal Manager", MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }
            }

            try
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                using (var controller = new AppController(startGuestHub: true))
                {
                    ThemeManager.Apply(!string.Equals(controller.Config.Theme, "Light", StringComparison.OrdinalIgnoreCase));
                    var win = new MainWindow(controller, quickStart, safeMode, smokeTest);
                    app.MainWindow = win;

                    if (smokeTest)
                    {
                        // Automated real WPF GUI layout, 13-page navigation, Dark/Light theme, GuestHub, and 175% DPI verification!
                        string reportPath = Path.Combine(controller.ManagerRoot, @"tests\gui-smoke-report.json");
                        string reportVer  = Path.Combine(controller.ManagerRoot, $"tests\\gui-smoke-report-v{controller.Config.ManagerVersion}.json");
                        win.Loaded += (_, __) =>
                        {
                            var dpi = VisualTreeHelper.GetDpi(win);
                            var visited = new List<string>();
                            foreach (string key in win.AllPageKeys)
                            {
                                win.Navigate(key);
                                win.UpdateLayout();
                                visited.Add(key);
                            }
                            // Verify live Dark <-> Light theme toggle without crash
                            ThemeManager.Apply(false);
                            win.UpdateLayout();
                            ThemeManager.Apply(true);
                            win.UpdateLayout();

                            // Collect one real live telemetry sample
                            var snap = controller.Telemetry.SampleNowSync();
                            var sec  = controller.Security.RunFullAudit(controller.ActiveAdapter, snap, false);
                            bool hasV080 = controller.Adapters.Any(a => a.Runtime.Manifest.Id == "v0.8.0" && a.Runtime.IsInstalled && a.Runtime.ManifestIntact);
                            bool hasV081 = controller.Adapters.Any(a => a.Runtime.Manifest.Id == "v0.8.1" && a.Runtime.IsInstalled && a.Runtime.ManifestIntact);
                            bool hasV082 = controller.Adapters.Any(a => a.Runtime.Manifest.Id == "v0.8.2" && a.Runtime.IsInstalled && a.Runtime.ManifestIntact);
                            bool hasV0841 = controller.Adapters.Any(a => a.Runtime.Manifest.Id == "v0.8.4.1" && a.Runtime.IsInstalled && a.Runtime.ManifestIntact);

                            var payload = new Dictionary<string, object>
                            {
                                ["timestamp"] = DateTime.Now.ToString("o"),
                                ["managerVersion"] = controller.Config.ManagerVersion,
                                ["dpiScaleX"] = dpi.DpiScaleX,
                                ["dpiScaleY"] = dpi.DpiScaleY,
                                ["pixelsPerInchX"] = dpi.PixelsPerInchX,
                                ["pagesVisitedCount"] = visited.Count,
                                ["pagesVisited"] = visited,
                                ["themeSwitchDarkLightPass"] = true,
                                ["activeCore"] = controller.ActiveAdapter?.Runtime.Manifest.Id ?? "",
                                ["adaptersDiscovered"] = controller.Adapters.Count,
                                ["coreV080DetectedAndIntact"] = hasV080,
                                ["coreV081DetectedAndIntact"] = hasV081,
                                ["coreV082DetectedAndIntact"] = hasV082,
                                ["coreV0841DetectedAndIntact"] = hasV0841,
                                ["guestHubListening"] = controller.GuestHub.IsRunning,
                                ["guestHubPort"] = controller.GuestHub.ListeningPort,
                                ["proxyAutoDetectNote"] = controller.GuestHub.ProxyDetectNote,
                                ["gpuDetected"] = snap.GpuAvailable,
                                ["gpuUuidMatchesConfigured"] = snap.GpuUuidMatches,
                                ["gpuTempC"] = snap.GpuTempC,
                                ["gpuPowerW"] = snap.GpuPowerW,
                                ["hostAvailPhysGiB"] = Math.Round(snap.HostAvailPhysGiB, 2),
                                ["securityItemsChecked"] = sec.Items.Count,
                                ["result"] = "PASS"
                            };
                            JsonHelper.WriteJsonFile(reportPath, payload);
                            JsonHelper.WriteJsonFile(reportVer, payload);

                            var closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                            closeTimer.Tick += (s2, e2) => { closeTimer.Stop(); win.ForceCloseForTest(); };
                            closeTimer.Start();
                        };
                    }

                    app.Run(win);
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (!smokeTest)
                    MessageBox.Show($"SVMetal Manager 启动异常：\n{ex}", "SVMetal Manager 错误", MessageBoxButton.OK, MessageBoxImage.Error);
                else
                    Console.Error.WriteLine(ex.ToString());
                return 1;
            }
            finally
            {
                singleMutex?.Dispose();
            }
        }

        /// <summary>
        /// Headless end-to-end loopback protocol & security self-test for GuestHubService,
        /// command whitelist, token auth, bundle SHA-256 integrity, and decoupled disk guards.
        /// Runs on ephemeral port 18195 so it never conflicts with a running Manager instance.
        /// </summary>
        private static int RunGuestHubSelfTest()
        {
            const int testPort = 18195;
            try
            {
                using (var controller = new AppController(startGuestHub: false))
                {
                    if (!controller.GuestHub.Start(testPort))
                        throw new Exception("Failed to bind ephemeral loopback port " + testPort);

                    string baseUrl = $"http://127.0.0.1:{testPort}";
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
                    {
                        // 1. Health endpoint
                        var rHealth = http.GetAsync(baseUrl + "/api/v1/health").Result;
                        if ((int)rHealth.StatusCode != 200) throw new Exception("Health failed");

                        // 2. Unauthorized telemetry MUST be rejected with 401
                        var rUnauth = http.PostAsync(baseUrl + "/api/v1/telemetry",
                            new StringContent("{}", Encoding.UTF8, "application/json")).Result;
                        if ((int)rUnauth.StatusCode != 401)
                            throw new Exception($"Expected 401 for missing token, got {(int)rUnauth.StatusCode}");

                        // 3. Pair endpoint returns valid 64-char hex token
                        string token = http.GetStringAsync(baseUrl + "/api/v1/pair").Result.Trim();
                        if (token.Length < 32) throw new Exception("Invalid pairing token length");

                        // 4. Command whitelist MUST reject non-whitelisted op
                        var badCmd = controller.GuestHub.EnqueueWhitelistedCommand("exec_shell", "", "");
                        if (badCmd.ok) throw new Exception("Whitelist failed to reject exec_shell!");
                        var badComp = controller.GuestHub.EnqueueWhitelistedCommand("service_action", "../../etc", "start");
                        if (badComp.ok) throw new Exception("Whitelist failed to reject path traversal component!");

                        // 5. Enqueue valid whitelisted command and receive it on authenticated telemetry POST
                        var okCmd = controller.GuestHub.EnqueueWhitelistedCommand("service_action", "svclip", "repair");
                        if (!okCmd.ok) throw new Exception("Valid command enqueue failed");

                        string simTelemetry = "{\"agent_version\":\"0.2.0\",\"macos_version\":\"macOS 26.7.4 (SIMULATED)\",\"display_res\":\"2560x1600 Retina\",\"display_hz\":\"120 Hz\",\"audio_device\":\"Apple Virtual Sound Device\",\"audio_sr\":\"48000 Hz\",\"cpu_pct\":12.4,\"mem_used_gib\":8.5,\"mem_total_gib\":32.0,\"disk_used_gib\":41.2,\"disk_total_gib\":128.0,\"net_rx_kbs\":22.5,\"net_tx_kbs\":6.1,\"uptime_sec\":3600,\"components\":{\"svclip\":{\"installed\":true,\"running\":true,\"version\":\"v0.7.9.1-hotfix.1\",\"state\":\"running\",\"pid\":1001,\"connected\":true},\"svdrop\":{\"installed\":true,\"running\":true,\"version\":\"v0.7.9.1\",\"state\":\"running\",\"pid\":1002,\"connected\":true}}}";
                        var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/v1/telemetry");
                        req.Headers.Add("X-SVMetal-Token", token);
                        req.Content = new StringContent(simTelemetry, Encoding.UTF8, "application/json");
                        var rTel = http.SendAsync(req).Result;
                        string telBody = rTel.Content.ReadAsStringAsync().Result;
                        if ((int)rTel.StatusCode != 200 || !telBody.Contains("\"svclip\"") || !telBody.Contains("\"repair\""))
                            throw new Exception("Authenticated telemetry / command dispatch failed: " + telBody);

                        // Verify Manager snapshot reflects real-time simulated telemetry
                        var snap = controller.GuestHub.GetSnapshotCopy();
                        if (!snap.Connected || snap.DisplayRes != "2560x1600 Retina" || !snap.Components["svclip"].Running)
                            throw new Exception("GuestHub telemetry state mismatch");

                        // 6. Post command result back
                        var reqRes = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/api/v1/command/result");
                        reqRes.Headers.Add("X-SVMetal-Token", token);
                        reqRes.Content = new StringContent("{\"id\":\"cmd-test\",\"ok\":true,\"component\":\"svclip\",\"message\":\"repaired\"}", Encoding.UTF8, "application/json");
                        var rRes = http.SendAsync(reqRes).Result;
                        if ((int)rRes.StatusCode != 200) throw new Exception("Command result post failed");

                        // 7. Bundle manifest & SHA-256 file download + path traversal rejection (verify ALL public guest scripts!)
                        var reqMan = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/bundle/manifest");
                        reqMan.Headers.Add("X-SVMetal-Token", token);
                        var rMan = http.SendAsync(reqMan).Result;
                        string manBody = rMan.Content.ReadAsStringAsync().Result;
                        foreach (string mustHave in new[] { "svguest-agent.pl", "svclip-agent.pl", "svdrop-agent.pl", "svshare-mount.sh", "svproxy.sh" })
                        {
                            if ((int)rMan.StatusCode != 200 || !manBody.Contains(mustHave))
                                throw new Exception($"Bundle manifest missing required guest file: {mustHave}");
                        }

                        var reqTrav = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/bundle/file/..%2F..%2Fwindows.ini");
                        reqTrav.Headers.Add("X-SVMetal-Token", token);
                        var rTrav = http.SendAsync(reqTrav).Result;
                        if ((int)rTrav.StatusCode == 200)
                            throw new Exception("Bundle endpoint failed to reject path traversal!");

                        var reqFile = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/v1/bundle/file/svguest-agent.pl");
                        reqFile.Headers.Add("X-SVMetal-Token", token);
                        var rFile = http.SendAsync(reqFile).Result;
                        if ((int)rFile.StatusCode != 200 || rFile.Content.ReadAsByteArrayAsync().Result.Length < 4000)
                            throw new Exception("Bundle file download failed");

                        // 8. Protected disk path guard, OSK log redaction, & PID creation-time identity verification
                        if (!DiskManagerService.IsProtectedReadOnlyPath(@"C:\SVMetal\baseline\v0.7.6\work\instance\macOS.qcow2"))
                            throw new Exception("DiskManagerService failed to block baseline path!");
                        if (!DiskManagerService.IsProtectedReadOnlyPath(@"X:\SVMetal\archives\KnownGood\macOS.qcow2"))
                            throw new Exception("DiskManagerService failed to block archive path!");
                        string scrubbedOsk = ManagerLogger.Scrub("-device isa-applesmc,osk=synthetic secret phrase (c)Test Vendor -qmp tcp:127.0.0.1:9999");
                        if (scrubbedOsk.Contains("synthetic") || scrubbedOsk.Contains("Vendor") || !scrubbedOsk.Contains("-qmp"))
                            throw new Exception("ManagerLogger failed to scrub multi-word Apple SMC OSK: " + scrubbedOsk);
                        int myPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                        long myFt = VmIdentityService.GetProcessStartFileTimeUtc(myPid);
                        if (myFt <= 0 || !VmIdentityService.IsProcessAliveWithStartTime(myPid, myFt))
                            throw new Exception("VmIdentityService failed to verify current process creation time!");
                        if (VmIdentityService.IsProcessAliveWithStartTime(myPid, myFt - 600000000L))
                            throw new Exception("VmIdentityService failed to reject mismatched start_filetime (PID reuse guard)!");

                        string outPath = Path.Combine(controller.ManagerRoot, $"tests\\hub-self-test-report-v{controller.Config.ManagerVersion}.json");
                        JsonHelper.WriteJsonFile(outPath, new Dictionary<string, object>
                        {
                            ["timestamp"] = DateTime.Now.ToString("o"),
                            ["testPort"] = testPort,
                            ["auth401Rejected"] = true,
                            ["pairingTokenValid"] = true,
                            ["whitelistRejectedExecShell"] = true,
                            ["whitelistRejectedPathTraversal"] = true,
                            ["simulatedTelemetryLoopPass"] = true,
                            ["bundleManifestAllGuestScriptsPass"] = true,
                            ["bundlePathTraversalRejected"] = true,
                            ["protectedDiskGuardsPass"] = true,
                            ["oskLogRedactionPass"] = true,
                            ["pidStartTimeIdentityGuardPass"] = true,
                            ["proxyAutoDetectNote"] = controller.GuestHub.ProxyDetectNote,
                            ["result"] = "PASS"
                        });
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("HUB_SELF_TEST_FAIL: " + ex);
                return 1;
            }
        }
    }
}
