using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using SVMetalManager.Adapters;
using SVMetalManager.Models;

namespace SVMetalManager.Services
{
    public class DiskManagerService
    {
        public const string ExpectedBaselineDiskSha256 = "3e25c614b716ad419c15470b61a846370fce8d0d0b08ce775b91729e612feb4e";
        private readonly string _svmetalRoot;
        private readonly ManagerLogger _logger;
        private static string _registeredRoot = "";
        private static string _registeredWorkDir = "";

        public DiskManagerService(string svmetalRoot, ManagerLogger logger)
        {
            _svmetalRoot = svmetalRoot;
            _logger = logger;
            _registeredRoot = svmetalRoot ?? "";
            _registeredWorkDir = string.IsNullOrEmpty(svmetalRoot) ? "" : Path.Combine(svmetalRoot, @"core\work");
        }

        public static void RegisterActiveWorkPath(string tiWorkPath)
        {
            if (!string.IsNullOrWhiteSpace(tiWorkPath)) _registeredWorkDir = tiWorkPath;
        }

        public string BaselineDiskPath => Path.Combine(_svmetalRoot, @"baseline\v0.7.6-RTX5060Ti\work\sv076\ti\instance\Tahoe-5060Ti.qcow2");
        public string DiskPoolDir => Path.Combine(_svmetalRoot, "disks");
        public string DiskPoolRegistryPath => Path.Combine(_svmetalRoot, @"disks\disks.json");
        public string UnifiedDailyDiskPath
        {
            get
            {
                string generic = Path.Combine(_svmetalRoot, @"disks\macOS-Daily.qcow2");
                if (File.Exists(generic)) return generic;
                string legacy = Path.Combine(_svmetalRoot, @"disks\Tahoe-Daily.qcow2");
                return File.Exists(legacy) ? legacy : generic;
            }
        }
        public string MigrateScriptPath => Path.Combine(_svmetalRoot, @"disks\Migrate-DailyDisk.ps1");

        public bool IsSvmetalVmRunning(ICoreAdapter adapter = null)
        {
            if (adapter != null && VmIdentityService.TryGetActiveSession(adapter.Runtime.TiWorkPath, out _))
                return true;
            if (VmIdentityService.TryGetActiveSession(Path.Combine(_svmetalRoot, @"core\work"), out _))
                return true;
            if (adapter != null && VmIdentityService.IsDiskLockActivelyHeld(adapter.Runtime.DiskPath, out _))
                return true;
            return false;
        }

        /// <summary>
        /// Session-verified check: returns true ONLY if an SVMetal-owned QEMU session (verified via active-session.json
        /// PID + creation FILETIME) is running. Never mistakes unrelated third-party QEMU VMs for SVMetal.
        /// </summary>
        public static bool IsAnyQemuRunning()
        {
            if (!string.IsNullOrEmpty(_registeredWorkDir) && VmIdentityService.TryGetActiveSession(_registeredWorkDir, out _))
                return true;
            if (!string.IsNullOrEmpty(_registeredRoot) && VmIdentityService.TryGetActiveSession(Path.Combine(_registeredRoot, @"core\work"), out _))
                return true;
            return false;
        }

        public static bool IsProtectedReadOnlyPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            string full = Path.GetFullPath(path);
            return Regex.IsMatch(full, @"\\baseline\\|\\archives\\|\\evidence\\|^G:\\", RegexOptions.IgnoreCase);
        }

        public List<SharedDiskEntry> InspectDiskPool()
        {
            var list = new List<SharedDiskEntry>();
            if (!File.Exists(DiskPoolRegistryPath)) return list;
            try
            {
                var d = JsonHelper.ReadDictFile(DiskPoolRegistryPath);
                if (d.TryGetValue("disks", out object rawObj) && rawObj is IEnumerable rawList)
                {
                    foreach (var item in rawList)
                    {
                        if (!(item is Dictionary<string, object> rawDict)) continue;
                        var ed = new Dictionary<string, object>(rawDict, StringComparer.OrdinalIgnoreCase);
                        string p = JsonHelper.GetStr(ed, "path");
                        bool exists = !string.IsNullOrEmpty(p) && File.Exists(p);
                        string lockP = p + ".svmetal.lock";
                        bool hasLock = !string.IsNullOrEmpty(p) && File.Exists(lockP);
                        string lockInfo = "";
                        if (hasLock) { try { lockInfo = File.ReadAllText(lockP, Encoding.UTF8).Trim(); } catch { } }
                        list.Add(new SharedDiskEntry
                        {
                            Id = JsonHelper.GetStr(ed, "id"),
                            Label = JsonHelper.GetStr(ed, "displayName", JsonHelper.GetStr(ed, "label")),
                            Path = p,
                            Format = JsonHelper.GetStr(ed, "format", "qcow2"),
                            Role = JsonHelper.GetStr(ed, "role", JsonHelper.GetStr(ed, "status", "daily")),
                            ReadOnly = JsonHelper.GetBool(ed, "read_only", false),
                            Exists = exists,
                            ActualGiB = exists ? new FileInfo(p).Length / 1073741824.0 : 0,
                            HasLockFile = hasLock,
                            LockInfo = lockInfo,
                            CompatibleCores = JsonHelper.GetStrList(ed, "compatibleCores").Count > 0
                                ? JsonHelper.GetStrList(ed, "compatibleCores")
                                : JsonHelper.GetStrList(ed, "compatible_cores"),
                            Notes = JsonHelper.GetStr(ed, "notes")
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("Disk", $"读取统一磁盘池清单失败: {ex.Message}");
            }
            return list;
        }

        public DiskStatusInfo InspectDisk(ICoreAdapter adapter)
        {
            var rt = adapter.Runtime;
            string lockPath = rt.DiskPath + ".svmetal.lock";
            bool hasLock = !string.IsNullOrEmpty(rt.DiskPath) && File.Exists(lockPath);
            string lockInfo = "";
            if (hasLock) { try { lockInfo = File.ReadAllText(lockPath, Encoding.UTF8).Trim(); } catch { } }

            var info = new DiskStatusInfo
            {
                DiskPath = rt.DiskPath,
                Exists = File.Exists(rt.DiskPath),
                IsDecoupledSharedDisk = rt.IsDecoupledDisk,
                DiskSourceLabel = rt.DiskSourceLabel,
                BaselineDiskPath = BaselineDiskPath,
                BaselineExists = File.Exists(BaselineDiskPath),
                HasActiveWriteLock = hasLock,
                WriteLockInfo = lockInfo,
                PoolDisks = InspectDiskPool()
            };

            try
            {
                string driveRoot = Path.GetPathRoot(rt.DiskPath);
                info.HostFreeGiB = new DriveInfo(driveRoot).AvailableFreeSpace / 1073741824.0;
            }
            catch { }

            if (info.Exists)
            {
                info.ActualGiB = new FileInfo(rt.DiskPath).Length / 1073741824.0;
                string cmp = Path.Combine(rt.TiWorkPath, "compare.log");
                info.CompareVerified = File.Exists(cmp) && File.ReadAllText(cmp).Trim() == "Images are identical.";

                string diskInfoFile = Path.Combine(rt.TiWorkPath, "disk.info");
                if (File.Exists(diskInfoFile))
                {
                    string raw = File.ReadAllText(diskInfoFile);
                    var m = Regex.Match(raw, @"virtual size:\s*(\d+)\s*GiB", RegexOptions.IgnoreCase);
                    if (m.Success && double.TryParse(m.Groups[1].Value, out double vgib)) info.VirtualGiB = vgib;
                }
                string chkFile = Path.Combine(rt.TiWorkPath, "disk-check.json");
                info.CheckSummary = File.Exists(chkFile) ? "已执行只读 qemu-img check（详见 disk-check.json）" : "未执行离线完整性检查";

                // Read snapshots non-destructively (read-only if SVMetal VM is not running)
                if (!IsSvmetalVmRunning(adapter))
                {
                    string imgExe = ResolveQemuImg(adapter);
                    if (!string.IsNullOrEmpty(imgExe))
                    {
                        var r = RunProcess(imgExe, $"snapshot -l \"{rt.DiskPath}\"");
                        if (r.rc == 0 && !string.IsNullOrWhiteSpace(r.stdout))
                        {
                            info.Snapshots = r.stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                .Where(l => !l.StartsWith("Snapshot list:") && !l.StartsWith("ID "))
                                .Select(l => l.Trim())
                                .ToList();
                        }
                    }
                }
            }
            else
            {
                info.CheckSummary = rt.Manifest.Capabilities.DecoupledDisk
                    ? "尚未关联日用磁盘（支持离线零复制迁移现有日用盘至 disks\\Tahoe-Daily.qcow2，无需重复复制 57 GiB）"
                    : "尚未冷复制独立磁盘（按需准备，避免重复占用 57 GiB 空间）";
            }
            return info;
        }

        private string ResolveQemuImg(ICoreAdapter adapter)
        {
            string pub = Path.Combine(adapter.Runtime.TiWorkPath, @"qemu\bin\qemu-img.exe");
            if (File.Exists(pub)) return pub;
            string local = Path.Combine(adapter.Runtime.TiWorkPath, @"fixed\qemu\bin\qemu-img.exe");
            if (File.Exists(local)) return local;
            string coreFallback = Path.Combine(_svmetalRoot, @"core\work\qemu\bin\qemu-img.exe");
            if (File.Exists(coreFallback)) return coreFallback;
            return "";
        }

        /// <summary>
        /// Zero-copy atomic offline migration of existing daily macOS disk into unified disks\Tahoe-Daily.qcow2.
        /// Strictly blocked if QEMU is running or source is a protected read-only baseline!
        /// </summary>
        public async Task<(bool ok, string message)> MigrateExistingDailyDiskAsync(string sourceDiskPath, bool createPreUpgradeSnapshot)
        {
            if (IsSvmetalVmRunning())
                return (false, "检测到 SVMetal 虚拟机正在运行！日用磁盘迁移必须在真实 macOS 完全正常关机后执行。");
            if (string.IsNullOrWhiteSpace(sourceDiskPath) || !File.Exists(sourceDiskPath))
                return (false, $"未找到源日用磁盘：{sourceDiskPath}");
            if (IsProtectedReadOnlyPath(sourceDiskPath))
                return (false, $"已阻止：严禁移动或修改只读冻结基线/容灾归档磁盘 ({sourceDiskPath})！");
            if (!File.Exists(MigrateScriptPath))
                return (false, $"未找到统一迁盘脚本：{MigrateScriptPath}");

            return await Task.Run(() =>
            {
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
                string snapArg = createPreUpgradeSnapshot ? " -CreateSnapshot" : "";
                var r = RunProcess(ps, $"-NoProfile -ExecutionPolicy Bypass -File \"{MigrateScriptPath}\" -SourcePath \"{sourceDiskPath}\"{snapArg}");
                if (r.rc != 0)
                {
                    string err = string.IsNullOrWhiteSpace(r.stderr) ? r.stdout : r.stderr;
                    _logger.Error("Disk", $"统一日用磁盘迁移失败: {err.Trim()}");
                    return (false, $"迁移失败: {err.Trim()}");
                }
                _logger.Info("Disk", $"统一日用磁盘零复制迁移完成: {sourceDiskPath} -> {UnifiedDailyDiskPath}");
                return (true, $"零复制原子迁移成功！所有兼容 Core 版本现在均可离线引用统一日用磁盘 {UnifiedDailyDiskPath}。");
            });
        }

        /// <summary>
        /// Offline-only QCOW2 internal snapshot creation for guest disk data rollback (distinct from Core rollback).
        /// </summary>
        public async Task<(bool ok, string message)> CreateQcow2SnapshotAsync(ICoreAdapter adapter, string snapshotName)
        {
            if (adapter.Runtime.Manifest.IsReadOnlyBaseline || IsProtectedReadOnlyPath(adapter.Runtime.DiskPath))
                return (false, "严禁对只读冻结基线磁盘创建或修改快照。");
            if (IsSvmetalVmRunning(adapter))
                return (false, "检测到 SVMetal 虚拟机正在运行！创建 QCOW2 快照必须在虚拟机完全关机后进行。");
            if (string.IsNullOrWhiteSpace(snapshotName) || !Regex.IsMatch(snapshotName, "^[A-Za-z0-9._\\-]{2,48}$"))
                return (false, "快照名称仅允许字母、数字、点、横杠或下划线（2-48 字符）。");
            if (!File.Exists(adapter.Runtime.DiskPath))
                return (false, "当前关联的虚拟磁盘不存在。");
            string imgExe = ResolveQemuImg(adapter);
            if (string.IsNullOrEmpty(imgExe)) return (false, "未找到 qemu-img.exe");

            return await Task.Run(() =>
            {
                var r = RunProcess(imgExe, $"snapshot -c \"{snapshotName}\" \"{adapter.Runtime.DiskPath}\"");
                if (r.rc != 0) return (false, $"创建快照失败: {r.stderr.Trim()}");
                _logger.Info("Disk", $"已创建离线 QCOW2 快照 '{snapshotName}' ({adapter.Runtime.DiskPath})");
                return (true, $"已成功创建客体磁盘快照「{snapshotName}」（仅用于客体数据回退，与 Core 版本回退完全独立）。");
            });
        }

        public async Task<(bool ok, string message)> ApplyQcow2SnapshotAsync(ICoreAdapter adapter, string snapshotName)
        {
            if (adapter.Runtime.Manifest.IsReadOnlyBaseline || IsProtectedReadOnlyPath(adapter.Runtime.DiskPath))
                return (false, "严禁修改只读冻结基线磁盘。");
            if (IsSvmetalVmRunning(adapter))
                return (false, "检测到 SVMetal 虚拟机正在运行！回滚 QCOW2 快照前必须完全关机。");
            if (string.IsNullOrWhiteSpace(snapshotName) || !Regex.IsMatch(snapshotName, "^[A-Za-z0-9._\\-]{2,48}$"))
                return (false, "无效的快照名称。");
            string imgExe = ResolveQemuImg(adapter);
            if (string.IsNullOrEmpty(imgExe)) return (false, "未找到 qemu-img.exe");

            return await Task.Run(() =>
            {
                var r = RunProcess(imgExe, $"snapshot -a \"{snapshotName}\" \"{adapter.Runtime.DiskPath}\"");
                if (r.rc != 0) return (false, $"恢复快照失败: {r.stderr.Trim()}");
                _logger.Info("Disk", $"已恢复离线 QCOW2 快照 '{snapshotName}' ({adapter.Runtime.DiskPath})");
                return (true, $"已将客体磁盘状态回退至快照「{snapshotName}」。");
            });
        }

        /// <summary>
        /// Streaming cold copy from frozen read-only baseline + SHA-256 verification + read-only qemu-img check.
        /// Strictly blocked if QEMU is running or target is frozen baseline.
        /// </summary>
        public async Task<(bool ok, string message)> PrepareIndependentDiskAsync(
            ICoreAdapter adapter, IProgress<(double pct, string stage)> progress, CancellationToken ct)
        {
            var rt = adapter.Runtime;
            if (rt.Manifest.IsReadOnlyBaseline)
                return (false, "严禁修改冻结基线虚拟磁盘。");
            if (IsSvmetalVmRunning(adapter))
                return (false, "检测到 SVMetal 虚拟机正在运行！所有磁盘复制/备份/恢复操作必须在虚拟机完全关闭后进行。");
            if (File.Exists(rt.DiskPath))
                return (true, $"磁盘已就绪：{rt.DiskPath}");
            if (!File.Exists(BaselineDiskPath))
                return (false, $"未找到基线源磁盘：{BaselineDiskPath}");

            long srcLen = new FileInfo(BaselineDiskPath).Length;
            long freeBytes = new DriveInfo(Path.GetPathRoot(rt.DiskPath)).AvailableFreeSpace;
            if (freeBytes < srcLen + 8L * 1024 * 1024 * 1024)
                return (false, $"目标磁盘剩余空间不足（需至少 {(srcLen / 1073741824.0 + 8):F1} GiB，当前 {freeBytes / 1073741824.0:F1} GiB）。");

            string tmpDst = rt.DiskPath + ".copying";
            _logger.Info("Disk", $"开始冷复制独立磁盘 -> {rt.DiskPath}");
            try
            {
                string shaHex = await CopyAndHashAsync(BaselineDiskPath, tmpDst, srcLen, progress, ct);
                if (!string.Equals(shaHex, ExpectedBaselineDiskSha256, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(tmpDst);
                    return (false, $"SHA-256 校验不匹配 ({shaHex} != {ExpectedBaselineDiskSha256})，已删除不完整副本。");
                }
                File.Move(tmpDst, rt.DiskPath);
                File.SetAttributes(rt.DiskPath, File.GetAttributes(rt.DiskPath) & ~FileAttributes.ReadOnly);

                progress?.Report((98, "正在执行只读 qemu-img info 与 check..."));
                var chk = await RunQemuImgCheckAsync(adapter);
                if (!chk.ok) return chk;

                File.WriteAllText(Path.Combine(rt.TiWorkPath, "compare.log"), "Images are identical." + Environment.NewLine, Encoding.ASCII);
                rt.DiskReady = true;
                progress?.Report((100, "独立虚拟磁盘准备完成并已通过 SHA-256 与只读检查"));
                _logger.Info("Disk", $"独立虚拟磁盘冷复制与校验完成: {rt.DiskPath}");
                return (true, "独立虚拟磁盘准备完成，SHA-256 与只读 qemu-img check 均通过。");
            }
            catch (OperationCanceledException)
            {
                try { if (File.Exists(tmpDst)) File.Delete(tmpDst); } catch { }
                return (false, "用户已取消磁盘冷复制，临时文件已清理。");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmpDst)) File.Delete(tmpDst); } catch { }
                _logger.Error("Disk", $"准备独立磁盘失败: {ex.Message}");
                return (false, $"准备独立磁盘失败: {ex.Message}");
            }
        }

        public async Task<(bool ok, string message)> RunQemuImgCheckAsync(ICoreAdapter adapter)
        {
            if (IsSvmetalVmRunning(adapter)) return (false, "请先完全关闭 SVMetal 虚拟机再执行离线 qemu-img 检查。");
            var rt = adapter.Runtime;
            if (!File.Exists(rt.DiskPath)) return (false, "当前版本尚未关联或准备虚拟磁盘。");
            string imgExe = ResolveQemuImg(adapter);
            if (string.IsNullOrEmpty(imgExe)) return (false, "未找到 qemu-img.exe");

            return await Task.Run(() =>
            {
                var rInfo = RunProcess(imgExe, $"info \"{rt.DiskPath}\"");
                if (rInfo.rc == 0) File.WriteAllText(Path.Combine(rt.TiWorkPath, "disk.info"), rInfo.stdout, new UTF8Encoding(false));

                var rChk = RunProcess(imgExe, $"check -f qcow2 --output=json \"{rt.DiskPath}\"");
                File.WriteAllText(Path.Combine(rt.TiWorkPath, "disk-check.json"), rChk.stdout, new UTF8Encoding(false));
                if (rChk.rc != 0)
                    return (false, $"qemu-img check 返回码 {rChk.rc}: {rChk.stderr.Trim()}");
                _logger.Info("Disk", $"qemu-img 只读完整性检查通过: {rt.DiskPath}");
                return (true, "qemu-img 只读完整性检查通过（0 损坏，详见 disk-check.json）。");
            });
        }

        public async Task<(bool ok, string message)> ColdBackupDiskAsync(
            ICoreAdapter adapter, string destBackupFile, IProgress<(double pct, string stage)> progress, CancellationToken ct)
        {
            if (IsSvmetalVmRunning(adapter)) return (false, "检测到 SVMetal 虚拟机正在运行！严禁热复制正在写入的虚拟磁盘。");
            var rt = adapter.Runtime;
            if (!File.Exists(rt.DiskPath)) return (false, "当前版本尚无虚拟磁盘可备份。");

            long len = new FileInfo(rt.DiskPath).Length;
            long freeBytes = new DriveInfo(Path.GetPathRoot(destBackupFile)).AvailableFreeSpace;
            if (freeBytes < len + 4L * 1024 * 1024 * 1024)
                return (false, "备份目标盘剩余空间不足。");

            string tmp = destBackupFile + ".tmp";
            try
            {
                string sha = await CopyAndHashAsync(rt.DiskPath, tmp, len, progress, ct);
                if (File.Exists(destBackupFile)) File.Delete(destBackupFile);
                File.Move(tmp, destBackupFile);
                File.WriteAllText(destBackupFile + ".sha256", $"{sha}  {Path.GetFileName(destBackupFile)}\n", Encoding.ASCII);
                _logger.Info("Disk", $"冷备份完成: {destBackupFile} (sha256={sha})");
                return (true, $"冷备份完成！SHA-256: {sha}");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return (false, $"冷备份失败: {ex.Message}");
            }
        }

        public async Task<(bool ok, string message)> RestoreDiskFromBackupAsync(
            ICoreAdapter adapter, string srcBackupFile, IProgress<(double pct, string stage)> progress, CancellationToken ct)
        {
            var rt = adapter.Runtime;
            if (rt.Manifest.IsReadOnlyBaseline || IsProtectedReadOnlyPath(rt.DiskPath))
                return (false, "严禁覆盖冻结基线磁盘。");
            if (IsSvmetalVmRunning(adapter)) return (false, "检测到 SVMetal 虚拟机正在运行！恢复前必须完全关闭虚拟机。");
            if (!File.Exists(srcBackupFile)) return (false, "未找到备份文件。");

            long len = new FileInfo(srcBackupFile).Length;
            string tmp = rt.DiskPath + ".restoring";
            try
            {
                string sha = await CopyAndHashAsync(srcBackupFile, tmp, len, progress, ct);
                string shaSidecar = srcBackupFile + ".sha256";
                if (File.Exists(shaSidecar))
                {
                    string expected = File.ReadAllText(shaSidecar).Trim().Split(' ')[0];
                    if (!string.Equals(expected, sha, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(tmp);
                        return (false, $"恢复中断：SHA-256 校验失败 ({sha} != {expected})。");
                    }
                }
                if (File.Exists(rt.DiskPath)) File.Delete(rt.DiskPath);
                File.Move(tmp, rt.DiskPath);
                rt.DiskReady = true;
                _logger.Info("Disk", $"已从冷备份恢复磁盘: {srcBackupFile} -> {rt.DiskPath}");
                return (true, $"已安全恢复虚拟磁盘（SHA-256: {sha}）。");
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                return (false, $"恢复失败: {ex.Message}");
            }
        }

        private static async Task<string> CopyAndHashAsync(string src, string dst, long totalBytes, IProgress<(double pct, string stage)> progress, CancellationToken ct)
        {
            return await Task.Run(() =>
            {
                byte[] buf = new byte[4 * 1024 * 1024]; // 4 MiB streaming buffer
                long copied = 0;
                DateTime lastReport = DateTime.MinValue;
                using (var sha = SHA256.Create())
                using (var fin = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var fout = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    int n;
                    while ((n = fin.Read(buf, 0, buf.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        fout.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, null, 0);
                        copied += n;
                        if ((DateTime.Now - lastReport).TotalMilliseconds >= 200)
                        {
                            double pct = totalBytes > 0 ? (copied * 96.0 / totalBytes) : 0;
                            progress?.Report((pct, $"冷复制与流式校验中... {copied / 1073741824.0:F2} / {totalBytes / 1073741824.0:F2} GiB"));
                            lastReport = DateTime.Now;
                        }
                    }
                    sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                }
            }, ct);
        }

        private static (int rc, string stdout, string stderr) RunProcess(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string e = p.StandardError.ReadToEnd();
                p.WaitForExit(45000);
                return (p.ExitCode, o, e);
            }
        }
    }
}
