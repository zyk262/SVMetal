param([ValidateSet('Check','Enum','Validate','Clock','Replay','Surface','Firmware','Guest','WSI')][string]$Mode='Check')
$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$x = Join-Path $coreRoot 'work'
$svRoot = $repoRoot

function Resolve-SVMetalPython {
 if ($env:SVMETAL_PYTHON -and (Test-Path -LiteralPath $env:SVMETAL_PYTHON)) { return $env:SVMETAL_PYTHON }
 $cmd = Get-Command python.exe -ErrorAction SilentlyContinue
 if ($cmd) { return $cmd.Source }
 $localPy = Get-ChildItem "$env:LOCALAPPDATA\Programs\Python\Python3*\python.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
 if ($localPy) { return $localPy.FullName }
 throw 'Python 3.10+ not found. Install Python 3 or set SVMETAL_PYTHON.'
}

function Read-ArgsMemoryMiB([string]$ArgsPath) {
 if (!(Test-Path -LiteralPath $ArgsPath)) { return 32768 }
 try {
  $arr = Get-Content -Raw -Encoding UTF8 -LiteralPath $ArgsPath | ConvertFrom-Json
  for ($i = 0; $i -lt $arr.Count - 1; $i++) {
   if ([string]$arr[$i] -eq '-m' -and ([string]$arr[$i + 1]) -match '^(\d+)M$') {
    return [int]$Matches[1]
   }
  }
 } catch {}
 return 32768
}

function Test-ActiveSvmetalSession([string]$WorkDir) {
 $sessPath = Join-Path $WorkDir 'active-session.json'
 if (!(Test-Path -LiteralPath $sessPath)) { return $null }
 try {
  $s = Get-Content -Raw -Encoding UTF8 -LiteralPath $sessPath | ConvertFrom-Json
  $qpid = [int]$s.qemu_pid
  $qft  = [int64]$s.qemu_start_filetime
  if ($qpid -gt 0) {
   $proc = Get-Process -Id $qpid -ErrorAction SilentlyContinue
   if ($proc -and $proc.ProcessName -like 'qemu-system-*') {
    if ($qft -le 0) { return $s }
    try {
     $actualFt = $proc.StartTime.ToFileTimeUtc()
     if ([math]::Abs($actualFt - $qft) -le 100000) { return $s }
    } catch { return $s }
   }
  }
 } catch {}
 return $null
}

$python = Resolve-SVMetalPython
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $x)) { New-Item -ItemType Directory -Path $x -Force | Out-Null }
Set-Location -LiteralPath $x

if (Test-Path -LiteralPath (Join-Path $x 'STOP.txt')) { throw 'STOP' }
$vmTomlPath = Join-Path $x 'instance\vm.toml'
if (!(Test-Path -LiteralPath $vmTomlPath)) {
 throw "Missing $vmTomlPath. Run core\scripts\Initialize-SVMetalInstance.ps1 first."
}
$icdLine = (Get-Content -LiteralPath $vmTomlPath | Where-Object { $_ -like 'driver_file*' } | Select-Object -First 1)
if (-not $icdLine) { throw "Missing driver_file entry in $vmTomlPath" }
$icd = ($icdLine -split "'")[1]
if (-not $icd -or !(Test-Path -LiteralPath $icd)) { throw "NVIDIA ICD manifest not found: $icd" }
if ((Split-Path $icd -Leaf) -ne 'nv-vk64.json' -or (Get-Content -Raw -Encoding UTF8 -LiteralPath $icd | ConvertFrom-Json).ICD.library_path -ne '.\nvoglv64.dll') {
 throw 'NVIDIA ICD mismatch'
}

$env:VK_DRIVER_FILES = $icd
$env:VK_ICD_FILENAMES = $env:VK_DRIVER_FILES
$env:VK_LOADER_DRIVERS_SELECT = 'nv-vk64.json'
$env:VK_LOADER_LAYERS_DISABLE = '~implicit~'
$env:VK_LOADER_DEBUG = 'driver'
$env:LIBVA_DRIVER_NAME = 'svmetal_disabled'
foreach ($n in 'VK_ADD_DRIVER_FILES','VK_INSTANCE_LAYERS','VK_LOADER_DRIVERS_DISABLE','VK_LAYER_PATH','VK_LOADER_DEVICE_SELECT','MESA_VK_DEVICE_SELECT','DRI_PRIME','VK_LOADER_LAYERS_ENABLE','VK_LOADER_LAYERS_ALLOW','VK_IMPLICIT_LAYER_PATH','VK_ADD_IMPLICIT_LAYER_PATH','VK_ADD_LAYER_PATH','MESA_VK_VERSION_OVERRIDE','MESA_VK_EXTENSIONS_OVERRIDE','GALLIUM_DRIVER','VK_LOADER_SETTINGS_PATH','REIMS_VGPU_WINDOW_BORDERLESS') {
 [Environment]::SetEnvironmentVariable($n, $null, 'Process')
}

if ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or !(whoami.exe /groups | Select-String 'S-1-16-8192\b')) {
 throw 'not medium'
}

if (!('SVMemory74' -as [type])) {
 Add-Type 'using System;using System.Runtime.InteropServices;public class SVMemory74{[DllImport("kernel32.dll")]static extern bool GlobalMemoryStatusEx([In,Out]ulong[] a);public static ulong[] Read(){ulong[] a=new ulong[8];a[0]=64;if(!GlobalMemoryStatusEx(a))throw new Exception("memory check");return a;}}'
}
$m = [SVMemory74]::Read()
$availPhysGiB   = [math]::Round($m[2] / 1GB, 2)
$availCommitGiB = [math]::Round($m[4] / 1GB, 2)
"$(Get-Date -Format o) availPhysGiB=$availPhysGiB availCommitGiB=$availCommitGiB" | Tee-Object -FilePath (Join-Path $x 'memory.log') -Append
if ($m[2] -lt 6GB -or $m[4] -lt 8GB) { throw 'Low memory or commit (< 6 GiB phys / 8 GiB commit)' }

# Session-aware QEMU check (never blocks on unrelated third-party QEMU VMs)
$activeSess = Test-ActiveSvmetalSession $x
if ($null -ne $activeSess) {
 throw "SVMetal QEMU session $($activeSess.session_id) is already running (PID=$($activeSess.qemu_pid))."
}

# Dynamic memory threshold derived from configured VM MemoryMiB + safe host headroom (+10 GiB phys / +12 GiB commit)
$argsPath = Join-Path $PSScriptRoot 'args.json'
$vmMemMiB = Read-ArgsMemoryMiB $argsPath
$vmMemGiB = [math]::Ceiling($vmMemMiB / 1024.0)
$reqPhysGiB   = [math]::Max(6.0,  $vmMemGiB + 10.0)
$reqCommitGiB = [math]::Max(8.0,  $vmMemGiB + 12.0)
if ($Mode -in 'Guest','Firmware' -and ($availPhysGiB -lt $reqPhysGiB -or $availCommitGiB -lt $reqCommitGiB)) {
 throw ("Keep >= {0:F0} GiB physical and >= {1:F0} GiB commit available for {2:F0} GiB VM (currently {3:F2} / {4:F2} GiB)" -f $reqPhysGiB, $reqCommitGiB, $vmMemGiB, $availPhysGiB, $availCommitGiB)
}

$manifestFile = Join-Path $PSScriptRoot 'manifest.txt'
if (Test-Path -LiteralPath $manifestFile) {
 foreach ($line in Get-Content -Encoding UTF8 -LiteralPath $manifestFile) {
  if ([string]::IsNullOrWhiteSpace($line)) { continue }
  $sha, $relOrAbs = $line -split ' ', 2
  $resolvedPath = if ([System.IO.Path]::IsPathRooted($relOrAbs)) { $relOrAbs } else {
   $candCore = Join-Path $coreRoot $relOrAbs
   if (Test-Path -LiteralPath $candCore) { $candCore } else { Join-Path $x $relOrAbs }
  }
  if (!(Test-Path -LiteralPath $resolvedPath)) { throw "Manifest file missing: $resolvedPath" }
  if ((Get-FileHash -Algorithm SHA256 -LiteralPath $resolvedPath).Hash -ne $sha) { throw "Hash mismatch: $resolvedPath" }
 }
}

. (Join-Path $PSScriptRoot 'Ti.ps1')
$gpuCfg = Get-SVMetalGpuConfig
$pciPair = ([string]$gpuCfg.pci_vendor_device).ToLower()
if ($pciPair -notmatch '^[0-9a-f]{4}:[0-9a-f]{4}$') { throw "Invalid pci_vendor_device in gpu.json: $pciPair" }
$pciParts = $pciPair -split ':'
$env:REIMS_VGPU_LOG = 'info'
$env:VK_LOADER_DEVICE_SELECT = "0x$($pciParts[0]):0x$($pciParts[1])"
$env:MESA_VK_DEVICE_SELECT = $pciPair
$env:SVMETAL_GPU_UUID = [string]$gpuCfg.uuid
$env:SVMETAL_GPU_PCI = $pciPair
$env:SVMETAL_GPU_NAME = [string]$gpuCfg.name
$groupFile = Join-Path $PSScriptRoot 'group.txt'
$group = if (Test-Path -LiteralPath $groupFile) { (Get-Content -LiteralPath $groupFile -Raw).Trim() } else { 'A' }
if ($group -cnotin 'A','B') { throw 'Unknown group' }
$env:SV075_GROUP = $group
$env:SV075_COPY = if ($group -eq 'B') { '1' } else { '0' }
$env:SV075_SERIAL = if ($group -eq 'B') { '1' } else { '0' }

$profilePath = Join-Path $PSScriptRoot 'profile.json'
if (!(Test-Path -LiteralPath $profilePath)) { throw 'Missing profile.json' }
$prof = Get-Content -Raw -Encoding UTF8 -LiteralPath $profilePath | ConvertFrom-Json
if ($prof.guest_mode -cnotin '1280x720','1920x1080','2560x1440','2560x1600') { throw "Unsupported guest_mode: $($prof.guest_mode)" }
$gScale = if ($prof.guest_scale -eq 2 -and $prof.guest_mode -in '2560x1440','2560x1600') { '2' } else { '1' }
$refreshHz = if ($prof.refresh_hz -eq 120) { 120 } else { 60 }
$windowMode = if ($prof.window_mode -eq 'fullscreen') { 'fullscreen' } else { 'windowed' }
$nicModel = if ($prof.nic_model) { [string]$prof.nic_model } else { 'virtio-net-pci' }
if ($nicModel -cnotin 'virtio-net-pci','vmxnet3','e1000-82545em') { throw "Unsupported nic_model: $nicModel" }

$audioBackend = if ($prof.audio_backend) { [string]$prof.audio_backend } else { 'dsound' }
if ($audioBackend -cnotin 'dsound','wav','none') { throw "Unsupported audio_backend: $audioBackend" }
$audioDevice = if ($prof.audio_device) { [string]$prof.audio_device } else { 'virtio-sound' }
if ($audioDevice -cnotin 'virtio-sound','usb-audio','hda','hybrid') { throw "Unsupported audio_device: $audioDevice" }
$audioProfile = if ($prof.audio_profile) { [string]$prof.audio_profile } else { 'studio' }
if ($audioProfile -cnotin 'low-latency','balanced','stable','studio') { throw "Unsupported audio_profile: $audioProfile" }
$audioFormat = if ($prof.audio_format) { ([string]$prof.audio_format).ToLower() } else { 'auto' }
if ($audioFormat -cnotin 'auto','f32','s16') { throw "Unsupported audio_format: $audioFormat" }
$audioAutoRate = if ($null -ne $prof.audio_auto_sample_rate) { [bool]$prof.audio_auto_sample_rate } else { $false }
$audioRateRaw = if ($audioAutoRate) { 'auto' } elseif ($null -ne $prof.audio_sample_rate) { [string]$prof.audio_sample_rate } else { 'auto' }
if ($audioRateRaw -cnotin 'auto','44100','48000') { throw "Unsupported audio_sample_rate: $audioRateRaw" }
$audioRate = $audioRateRaw
$qemuPriority = if ($prof.qemu_priority) { ([string]$prof.qemu_priority).ToLower() } else { 'above_normal' }
if ($qemuPriority -cnotin 'normal','above_normal') { throw "Unsupported qemu_priority: $qemuPriority" }
$audioBuf = if ($prof.audio_buffer_samples) { [int]$prof.audio_buffer_samples } else { 256 }
if ($audioBuf -notin 64,128,256,512) { throw "Unsupported audio_buffer_samples: $audioBuf" }
$midiPort = if ($prof.midi_port) { [int]$prof.midi_port } else { 5004 }
$sharePort = if ($prof.file_share_port) { [int]$prof.file_share_port } else { 18080 }
$dropTarget = if ($prof.drop_target) { [string]$prof.drop_target } else { 'desktop' }
if ($dropTarget -cnotin 'desktop','downloads','dedicated') { throw "Unsupported drop_target: $dropTarget" }
$dropPort = if ($prof.drop_port) { [int]$prof.drop_port } else { 18090 }
if ($dropPort -lt 1024 -or $dropPort -gt 65535) { throw "Unsupported drop_port: $dropPort" }
$usbWhitelist = @()
if ($null -ne $prof.usb_whitelist) { $usbWhitelist = @($prof.usb_whitelist | ForEach-Object { ([string]$_).Trim().ToLower() } | Where-Object { $_ -ne '' }) }
$staticForbiddenUsb = @('0bda:9210','0e8d:7925','32c2:0018')
foreach ($vp in $usbWhitelist) {
 if ($vp -notmatch '^[0-9a-f]{4}:[0-9a-f]{4}$' -or $vp -in $staticForbiddenUsb) { throw "Unsafe usb_whitelist entry: $vp" }
}

# Resolve decoupled disk path (profile.disk_path -> disks/disks.json -> disks/macOS-Daily.qcow2 -> local instance qcow2)
$resolvedDisk = ''
if ($prof.disk_path -and [string]$prof.disk_path -ne '') {
 $resolvedDisk = [System.IO.Path]::GetFullPath([string]$prof.disk_path)
} else {
 $diskReg = Join-Path $svRoot 'disks\disks.json'
 if (Test-Path -LiteralPath $diskReg) {
  $dr = Get-Content -Raw -Encoding UTF8 -LiteralPath $diskReg | ConvertFrom-Json
  $act = $dr.disks | Where-Object { $_.id -eq $dr.activeDailyDiskId } | Select-Object -First 1
  if ($act -and (Test-Path -LiteralPath $act.path)) { $resolvedDisk = [System.IO.Path]::GetFullPath([string]$act.path) }
 }
}
if (-not $resolvedDisk) {
 foreach ($cand in @(
  (Join-Path $svRoot 'disks\macOS-Daily.qcow2'),
  (Join-Path $svRoot 'disks\Tahoe-Daily.qcow2'),
  (Join-Path $x 'instance\macOS-Daily.qcow2'),
  (Join-Path $x 'instance\Tahoe-5060Ti.qcow2')
 )) {
  if (Test-Path -LiteralPath $cand) { $resolvedDisk = $cand; break }
 }
 if (-not $resolvedDisk) { $resolvedDisk = Join-Path $svRoot 'disks\macOS-Daily.qcow2' }
}
if ($resolvedDisk -match '\\baseline\\|\\archives\\|\\evidence\\|^G:\\') { throw "Refused protected read-only disk path: $resolvedDisk" }

$env:REIMS_VGPU_WINDOW_REFRESH_RATE = [string]$refreshHz
$env:SV080_REFRESH_HZ = [string]$refreshHz
$env:SV080_WINDOW_MODE = $windowMode
$env:SV080_DISK_PATH = $resolvedDisk
if ($windowMode -eq 'fullscreen') { $env:REIMS_VGPU_WINDOW_BORDERLESS = '1' }
$env:SV077_GUEST_MODE = $prof.guest_mode
$env:SV077_GUEST_SCALE = $gScale
$env:SV077_RESIZE_DEBOUNCE_MS = [string]([int]$prof.resize_debounce_ms)
$env:SV077_CLIPBOARD = if ($prof.clipboard) { '1' } else { '0' }
$env:SV078_NETWORK = if ($prof.network) { '1' } else { '0' }
$env:SV083_GLOBAL_PROXY = if ($prof.global_proxy) { '1' } else { '0' }
$env:SV083_GLOBAL_PROXY_ADDR = if ($prof.global_proxy_addr) { [string]$prof.global_proxy_addr } else { '' }
$env:SV078_NIC_MODEL = $nicModel
$env:SV078_TOOLS_ISO = if ($prof.tools_iso) { '1' } else { '0' }
$env:SV079_AUDIO = if ($prof.audio) { '1' } else { '0' }
$env:SV079_AUDIO_BACKEND = $audioBackend
$env:SV079_AUDIO_DEVICE = $audioDevice
$env:SV079_AUDIO_PROFILE = $audioProfile
$env:SV0841_AUDIO_FORMAT = $audioFormat
$env:SV079_AUDIO_RATE = [string]$audioRate
$env:SV084_QEMU_PRIORITY = $qemuPriority
$env:SV079_AUDIO_BUFFER = [string]$audioBuf
$env:SV079_AUDIO_INPUT = if ($prof.audio_input) { '1' } else { '0' }
$env:SV079_MIDI = if ($prof.midi) { '1' } else { '0' }
$env:SV079_MIDI_PORT = [string]$midiPort
$env:SV079_FILE_SHARE = if ($prof.file_share) { '1' } else { '0' }
$env:SV079_FILE_SHARE_PORT = [string]$sharePort
$env:SV0791_DRAG_DROP = if ($prof.drag_drop) { '1' } else { '0' }
$env:SV0791_DROP_TARGET = $dropTarget
$env:SV0791_DROP_PORT = [string]$dropPort
$env:SV0791_DROP_UI = if ($null -eq $prof.drop_ui -or $prof.drop_ui) { '1' } else { '0' }
$env:SV079_USB_PASSTHROUGH = if ($prof.usb_passthrough) { '1' } else { '0' }

Write-Output "SV0841 $group mode=$($prof.guest_mode)@${refreshHz}Hz scale=$gScale win=$windowMode prio=$qemuPriority audio=$audioProfile/$audioFormat/$audioRate global_proxy=$($env:SV083_GLOBAL_PROXY) mem=${vmMemMiB}M disk=$resolvedDisk"

# Validate Check/Firmware markers exist (watch.py additionally verifies GPU/driver/DLL/profile JSON fingerprints)
if ($Mode -eq 'Guest' -and !(Test-Path -LiteralPath (Join-Path $x 'passed-Check.txt'))) { throw 'Run Check first' }
$fwTag = Join-Path $x "passed-$group-$($prof.guest_mode)-${refreshHz}hz.txt"
$fwLegacy = Join-Path $x "passed-$group-$($prof.guest_mode).txt"
if ($Mode -eq 'Guest' -and !(Test-Path -LiteralPath $fwTag) -and !($refreshHz -eq 60 -and (Test-Path -LiteralPath $fwLegacy))) {
 throw "No passing firmware evidence for group $group mode $($prof.guest_mode)@${refreshHz}Hz"
}

[Environment]::SetEnvironmentVariable('REIMS_VGPU_WINDOW', $null, 'Process')
$guardFile = Join-Path $x 'guard.alive'
if (!(Test-Path -LiteralPath $guardFile)) { throw 'Start Watch-NVIDIA.ps1 in a separate admin console first' }
$guardAge = ((Get-Date) - (Get-Item -LiteralPath $guardFile).LastWriteTime).TotalSeconds
$guardLines = @(Get-Content -LiteralPath $guardFile -ErrorAction SilentlyContinue)
$guardPid = 0
$guardStartTicks = [int64]0
if ($guardLines.Count -ge 1 -and [int]::TryParse($guardLines[0].Trim(), [ref]$guardPid)) {
 foreach ($gl in $guardLines | Select-Object -Skip 1) {
  if ($gl -match '^start_ticks=(\d+)$') { $guardStartTicks = [int64]$Matches[1] }
 }
 $gp = Get-Process -Id $guardPid -ErrorAction SilentlyContinue
 if (-not $gp) { throw "Independent monitor PID $guardPid is no longer running; restart Watch-NVIDIA.ps1" }
 if ($guardStartTicks -gt 0) {
  try {
   $actualFt = $gp.StartTime.ToFileTimeUtc()
   if ([math]::Abs($actualFt - $guardStartTicks) -gt 100000) {
    throw "Independent monitor PID $guardPid was reused by another process; restart Watch-NVIDIA.ps1"
   }
  } catch [System.ComponentModel.Win32Exception] {
   # Expected when Medium-IL queries an elevated process handle; monitor_guard.py also validates heartbeat ticks
  }
 }
}
if ($guardAge -gt 15) { throw "Watch-NVIDIA.ps1 heartbeat stale ($([math]::Round($guardAge,1))s > 15s); check admin console" }

$sample = Read-TiSample
$sample | Export-Csv (Join-Path $x 'preflight.csv') -Append -NoTypeInformation
Test-TiLimits $sample
$idleUtil = if ($gpuCfg.idle_max_util_pct) { [int]$gpuCfg.idle_max_util_pct } else { 10 }
$idlePower = if ($gpuCfg.idle_max_power_w) { [double]$gpuCfg.idle_max_power_w } else { 45.0 }
if ([int]$sample.gpu_util -gt $idleUtil -or [double]$sample.average_power_draw -gt $idlePower) { throw 'Selected NVIDIA GPU is busy' }
& $python -I -u (Join-Path $PSScriptRoot 'watch.py') $Mode
if ($LASTEXITCODE) { throw "Stopped. See $(Join-Path $x 'runs')" }
