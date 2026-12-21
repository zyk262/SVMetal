# SVMetal Core v0.8.2 — Fresh-Windows Instance Initializer
# Generates local (gitignored) args.json, vm.toml, profile.json, and manifest.txt from portable templates.
# Never ships or hardcodes macOS images, OVMF/OpenCore binaries, GPU UUIDs, or Apple SMC keys.
param(
  [string]$QemuDir = '',
  [string]$InstanceDir = '',
  [string]$GuestDiskPath = '',
  [string]$AppleSmcOsk = $env:SVMETAL_APPLE_OSK,
  [int]$CpuCores = 8,
  [int]$MemoryMiB = 32768
)
$ErrorActionPreference = 'Stop'

$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$cfgDir   = Join-Path $coreRoot 'config'
$workDir  = Join-Path $coreRoot 'work'

if (-not $QemuDir)     { $QemuDir     = Join-Path $workDir 'qemu' }
if (-not $InstanceDir) { $InstanceDir = Join-Path $workDir 'instance' }
if (-not $GuestDiskPath) { $GuestDiskPath = Join-Path $repoRoot 'disks\macOS-Daily.qcow2' }

$gpuJsonPath = Join-Path $cfgDir 'gpu.json'
if (!(Test-Path $gpuJsonPath)) {
  throw "Missing $gpuJsonPath. Run core\scripts\Configure-Gpu.ps1 first to lock your NVIDIA GPU UUID."
}
$gpu = Get-Content -Raw -Encoding UTF8 $gpuJsonPath | ConvertFrom-Json
if (-not $gpu.uuid -or $gpu.uuid -eq 'GPU-00000000-0000-0000-0000-000000000000') {
  throw 'gpu.json contains placeholder UUID. Run core\scripts\Configure-Gpu.ps1 first.'
}

# Auto-discover NVIDIA Vulkan ICD manifest (nv-vk64.json) in Windows DriverStore
$icdFile = Get-ChildItem "$env:windir\System32\DriverStore\FileRepository" -Filter 'nv-vk64.json' -Recurse -ErrorAction SilentlyContinue |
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

$romFile = Get-ChildItem $InstanceDir -Filter 'ReimsGraphics-*.rom' -ErrorAction SilentlyContinue | Select-Object -First 1
$romName = if ($romFile) { $romFile.Name } else { 'ReimsGraphics.rom' }

$qemuShare = Join-Path $QemuDir 'share'
$esc = { param([string]$s) $s.Replace('\', '\\') }

$argsTpl = Get-Content -Raw -Encoding UTF8 (Join-Path $cfgDir 'args.template.json')
$argsRendered = $argsTpl `
  .Replace('${QEMU_SHARE_DIR}', (& $esc $qemuShare)) `
  .Replace('${INSTANCE_DIR}', (& $esc $InstanceDir)) `
  .Replace('${GUEST_DISK_PATH}', (& $esc $GuestDiskPath)) `
  .Replace('${REIMS_ROM_FILE}', $romName) `
  .Replace('${APPLE_SMC_OSK}', $AppleSmcOsk) `
  .Replace('${CPU_CORES}', [string]$CpuCores) `
  .Replace('${MEMORY_MIB}', [string]$MemoryMiB)
[System.IO.File]::WriteAllText((Join-Path $PSScriptRoot 'args.json'), $argsRendered, [System.Text.UTF8Encoding]::new($false))

$vmTpl = Get-Content -Raw -Encoding UTF8 (Join-Path $cfgDir 'vm.template.toml')
$vmRendered = $vmTpl `
  .Replace('${GUEST_DISK_PATH}', $GuestDiskPath) `
  .Replace('${NVIDIA_VULKAN_ICD}', $icdFile.FullName) `
  .Replace('${GPU_PCI_VENDOR_DEVICE}', [string]$gpu.pci_vendor_device) `
  .Replace('${GPU_NAME}', [string]$gpu.name) `
  .Replace('${CPU_CORES}', [string]$CpuCores) `
  .Replace('${MEMORY_MIB}', [string]$MemoryMiB)
[System.IO.File]::WriteAllText((Join-Path $InstanceDir 'vm.toml'), $vmRendered, [System.Text.UTF8Encoding]::new($false))

$profPath = Join-Path $PSScriptRoot 'profile.json'
if (!(Test-Path $profPath)) {
  Copy-Item (Join-Path $cfgDir 'profile.default.json') $profPath
}

Write-Output "Initialized SVMetal Core v0.8.2 instance:"
Write-Output "  ICD:      $($icdFile.FullName)"
Write-Output "  GPU:      $($gpu.name) ($($gpu.uuid))"
Write-Output "  args:     $(Join-Path $PSScriptRoot 'args.json')"
Write-Output "  vm.toml:  $(Join-Path $InstanceDir 'vm.toml')"
Write-Output "  profile:  $profPath"
