# SVMetal Core v0.8.4.1 — Fresh-Windows Instance Initializer (Idempotent, Path-Safe)
# Generates local (gitignored) args.json, vm.toml, profile.json, and manifest.txt from portable templates.
# Never ships or hardcodes macOS images, OVMF/OpenCore binaries, GPU UUIDs, or Apple SMC keys.
param(
  [string]$QemuDir = '',
  [string]$InstanceDir = '',
  [string]$GuestDiskPath = '',
  [string]$AppleSmcOsk = $env:SVMETAL_APPLE_OSK,
  [int]$CpuCores = 8,
  [int]$MemoryMiB = 32768,
  [switch]$Force
)
$ErrorActionPreference = 'Stop'

$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$cfgDir   = Join-Path $coreRoot 'config'
$workDir  = Join-Path $coreRoot 'work'

if (-not $QemuDir)       { $QemuDir       = Join-Path $workDir 'qemu' }
if (-not $InstanceDir)   { $InstanceDir   = Join-Path $workDir 'instance' }
if (-not $GuestDiskPath) { $GuestDiskPath = Join-Path $repoRoot 'disks\macOS-Daily.qcow2' }

$gpuJsonPath = Join-Path $cfgDir 'gpu.json'
if (!(Test-Path -LiteralPath $gpuJsonPath)) {
  throw "Missing $gpuJsonPath. Run core\scripts\Configure-Gpu.ps1 first to lock your NVIDIA GPU UUID."
}
$gpu = Get-Content -Raw -Encoding UTF8 -LiteralPath $gpuJsonPath | ConvertFrom-Json
if (-not $gpu.uuid -or $gpu.uuid -eq 'GPU-00000000-0000-0000-0000-000000000000') {
  throw 'gpu.json contains placeholder UUID. Run core\scripts\Configure-Gpu.ps1 first.'
}

# Auto-discover NVIDIA Vulkan ICD manifest (nv-vk64.json) in Windows DriverStore
$driverStore = Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository'
$icdFile = Get-ChildItem -LiteralPath $driverStore -Filter 'nv-vk64.json' -Recurse -ErrorAction SilentlyContinue |
  Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $icdFile) {
  throw 'Could not locate NVIDIA Vulkan ICD manifest (nv-vk64.json) in Windows DriverStore.'
}

if (-not $AppleSmcOsk) {
  Write-Warning 'APPLE_SMC_OSK was not supplied (-AppleSmcOsk or SVMETAL_APPLE_OSK). Writing placeholder into local args.json; replace before booting macOS in compliance with Apple software license terms.'
  $AppleSmcOsk = 'REPLACE_WITH_YOUR_APPLE_SMC_OSK'
}

New-Item -ItemType Directory -Path $InstanceDir -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $workDir 'runs') -Force | Out-Null

$romFile = Get-ChildItem -LiteralPath $InstanceDir -Filter 'ReimsGraphics-*.rom' -ErrorAction SilentlyContinue | Select-Object -First 1
$romName = if ($romFile) { $romFile.Name } else { 'ReimsGraphics.rom' }

$qemuShareSub = Join-Path $QemuDir 'share\qemu'
$qemuShare = if (Test-Path -LiteralPath $qemuShareSub) { $qemuShareSub } else { Join-Path $QemuDir 'share' }
$argsPath  = Join-Path $PSScriptRoot 'args.json'
$vmPath    = Join-Path $InstanceDir 'vm.toml'
$profPath  = Join-Path $PSScriptRoot 'profile.json'
$manPath   = Join-Path $PSScriptRoot 'manifest.txt'
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

# 1. args.json (idempotent unless -Force)
if ($Force -or !(Test-Path -LiteralPath $argsPath)) {
  $tplArr = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $cfgDir 'args.template.json') | ConvertFrom-Json
  $renderedArr = @()
  foreach ($item in $tplArr) {
    $s = [string]$item
    $s = $s.Replace('${QEMU_SHARE_DIR}', $qemuShare)
    $s = $s.Replace('${INSTANCE_DIR}', $InstanceDir)
    $s = $s.Replace('${GUEST_DISK_PATH}', $GuestDiskPath)
    $s = $s.Replace('${REIMS_ROM_FILE}', $romName)
    $s = $s.Replace('${APPLE_SMC_OSK}', $AppleSmcOsk)
    $s = $s.Replace('${CPU_CORES}', [string]$CpuCores)
    $s = $s.Replace('${MEMORY_MIB}', [string]$MemoryMiB)
    $renderedArr += $s
  }
  $argsJson = ($renderedArr | ConvertTo-Json -Depth 4) + "`r`n"
  [System.IO.File]::WriteAllText($argsPath, $argsJson, $utf8NoBom)
  Write-Output "  [WRITE] args.json -> $argsPath"
} else {
  Write-Output "  [KEEP]  args.json already exists (pass -Force to regenerate): $argsPath"
}

# 2. vm.toml (idempotent unless -Force)
if ($Force -or !(Test-Path -LiteralPath $vmPath)) {
  $vmRendered = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $cfgDir 'vm.template.toml')
  $vmRendered = $vmRendered.Replace('${GUEST_DISK_PATH}', $GuestDiskPath)
  $vmRendered = $vmRendered.Replace('${NVIDIA_VULKAN_ICD}', $icdFile.FullName)
  $vmRendered = $vmRendered.Replace('${GPU_PCI_VENDOR_DEVICE}', [string]$gpu.pci_vendor_device)
  $vmRendered = $vmRendered.Replace('${GPU_NAME}', [string]$gpu.name)
  $vmRendered = $vmRendered.Replace('${CPU_CORES}', [string]$CpuCores)
  $vmRendered = $vmRendered.Replace('${MEMORY_MIB}', [string]$MemoryMiB)
  [System.IO.File]::WriteAllText($vmPath, $vmRendered, $utf8NoBom)
  Write-Output "  [WRITE] vm.toml   -> $vmPath"
} else {
  Write-Output "  [KEEP]  vm.toml already exists (pass -Force to regenerate): $vmPath"
}

# 3. profile.json (idempotent unless -Force)
if ($Force -or !(Test-Path -LiteralPath $profPath)) {
  Copy-Item -LiteralPath (Join-Path $cfgDir 'profile.default.json') -Destination $profPath -Force
  Write-Output "  [WRITE] profile.json -> $profPath"
} else {
  Write-Output "  [KEEP]  profile.json already exists (pass -Force to reset): $profPath"
}

# 4. Generate/refresh manifest.txt for Core script integrity checks (relative to core/)
$trackedScripts = @(
  'scripts\Standard-NVIDIA.ps1',
  'scripts\Start-NVIDIA.ps1',
  'scripts\Watch-NVIDIA.ps1',
  'scripts\Ti.ps1',
  'scripts\events.ps1',
  'scripts\watch.py',
  'scripts\monitor_guard.py',
  'scripts\power_guard.py',
  'scripts\session_guard.py',
  'scripts\NVIDIA-Mode.cmd'
)
$manLines = New-Object System.Collections.Generic.List[string]
foreach ($rel in $trackedScripts) {
  $full = Join-Path $coreRoot $rel
  if (Test-Path -LiteralPath $full) {
    $h = (Get-FileHash -Algorithm SHA256 -LiteralPath $full).Hash.ToUpper()
    $manLines.Add("$h $rel")
  }
}
[System.IO.File]::WriteAllText($manPath, (($manLines -join "`r`n") + "`r`n"), $utf8NoBom)
Write-Output "  [WRITE] manifest.txt ($($manLines.Count) core runtime files hashed)"

# 5. Report runtime readiness of user-supplied files
$missingRuntime = @()
$checkMap = @(
  @{ Label = 'QEMU binary';   Path = (Join-Path $QemuDir 'bin\qemu-system-x86_64.exe') },
  @{ Label = 'Reims DLL';     Path = (Join-Path $QemuDir 'bin\reims_vgpu_c.dll') },
  @{ Label = 'OVMF_CODE.fd';  Path = (Join-Path $InstanceDir 'OVMF_CODE.fd') },
  @{ Label = 'OVMF_VARS.fd';  Path = (Join-Path $InstanceDir 'OVMF_VARS.fd') },
  @{ Label = 'Reims ROM';     Path = (Join-Path $InstanceDir $romName) },
  @{ Label = 'OpenCore disk'; Path = (Join-Path $InstanceDir 'opencore.qcow2') },
  @{ Label = 'macOS disk';    Path = $GuestDiskPath }
)
foreach ($c in $checkMap) {
  if (!(Test-Path -LiteralPath $c.Path)) { $missingRuntime += "$($c.Label): $($c.Path)" }
}

Write-Output "Initialized SVMetal Core v0.8.4.1 instance:"
Write-Output "  ICD:      $($icdFile.FullName)"
Write-Output "  GPU:      $($gpu.name) ($($gpu.uuid))"
Write-Output "  CPU/Mem:  ${CpuCores} cores / ${MemoryMiB} MiB"
if ($missingRuntime.Count -gt 0) {
  Write-Output '  Missing user-supplied runtime files (required before Firmware/Guest launch):'
  foreach ($m in $missingRuntime) { Write-Output "    - $m" }
}
