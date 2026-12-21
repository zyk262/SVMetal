# SVMetal One-Stop Windows 11 Environment Check, Build & Deployment Assistant
# Works on any fresh Windows 11 x64 host — zero personal paths, zero hardcoded GPU UUIDs,
# zero macOS images or Apple keys bundled.
param(
  [switch]$CheckOnly,
  [switch]$NonInteractive,
  [switch]$BuildCore,
  [switch]$CreateShortcuts,
  [string]$GpuUuid = '',
  [string]$QemuDir = '',
  [string]$GuestDiskPath = '',
  [int]$Jobs = 4
)
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path $PSScriptRoot -Parent
$coreDir  = Join-Path $repoRoot 'core'
$mgrDir   = Join-Path $repoRoot 'manager'

Write-Output '=================================================================='
Write-Output '  SVMetal Setup & Preflight Assistant (Core v0.8.2 + Manager v0.2.4)'
Write-Output '=================================================================='
Write-Output "Repository Root: $repoRoot"

# 1. Host OS, CPU Virtualization & WHPX Check
$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$totalRamGiB = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
$freeRamGiB  = [math]::Round($os.FreePhysicalMemory / 1MB, 1)

$whpxState = 'Unknown (check manually in Optional Features)'
try {
  $feat = Get-WindowsOptionalFeature -Online -FeatureName HypervisorPlatform -ErrorAction SilentlyContinue
  if ($feat) { $whpxState = [string]$feat.State }
} catch {
  $whpxState = 'Requires Admin to query (enable "Windows Hypervisor Platform" in Optional Features)'
}

Write-Output "`n[1/5] Windows Host & Hardware Environment"
Write-Output "  OS:                 $($os.Caption) (Build $($os.BuildNumber))"
Write-Output "  CPU:                $($cpu.Name) ($($cpu.NumberOfCores)C/$($cpu.NumberOfLogicalProcessors)T, VT/SVM=$($cpu.VirtualizationFirmwareEnabled))"
Write-Output "  Memory:             ${freeRamGiB} GiB free / ${totalRamGiB} GiB total (32 GiB VM requires >=42 GiB free)"
Write-Output "  WHPX Feature:       $whpxState"

# 2. GPU & NVIDIA Vulkan ICD Discovery (no hardcoded GPU!)
Write-Output "`n[2/5] NVIDIA GPU & Vulkan ICD Detection"
$nvidiaSmi = Join-Path $env:windir 'System32\nvidia-smi.exe'
if (!(Test-Path $nvidiaSmi)) {
  $cmd = Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue
  $nvidiaSmi = if ($cmd) { $cmd.Source } else { '' }
}
$detectedGpus = @()
if ($nvidiaSmi) {
  $raw = & $nvidiaSmi --query-gpu=index,name,uuid,pci.device_id,pci.bus_id --format=csv,noheader 2>$null
  foreach ($line in @($raw)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $p = $line -split ',\s*'
    if ($p.Count -ge 5) {
      $detectedGpus += [pscustomobject]@{ Index = $p[0].Trim(); Name = $p[1].Trim(); Uuid = $p[2].Trim(); DeviceId = $p[3].Trim(); BusId = $p[4].Trim() }
      Write-Output "  GPU [$($p[0].Trim())]: $($p[1].Trim()) | PCI=$($p[3].Trim()) | Bus=$($p[4].Trim()) | UUID=$($p[2].Trim())"
    }
  }
} else {
  Write-Output '  [WARN] nvidia-smi.exe not found — install an NVIDIA Vulkan driver before launching VMs.'
}
$icd = Get-ChildItem "$env:windir\System32\DriverStore\FileRepository" -Filter 'nv-vk64.json' -Recurse -ErrorAction SilentlyContinue |
  Sort-Object LastWriteTime -Descending | Select-Object -First 1
Write-Output "  NVIDIA Vulkan ICD:  $(if ($icd) { $icd.FullName } else { 'NOT FOUND' })"

# 3. Toolchain Discovery
Write-Output "`n[3/5] Build & Runtime Dependencies"
$hasGit = [bool](Get-Command git.exe -ErrorAction SilentlyContinue)
$pyExe = if ($env:SVMETAL_PYTHON -and (Test-Path $env:SVMETAL_PYTHON)) { $env:SVMETAL_PYTHON } else {
  $c = Get-Command python.exe -ErrorAction SilentlyContinue
  if ($c) { $c.Source } else { '' }
}
$hasCargo = [bool](Get-Command cargo.exe -ErrorAction SilentlyContinue)
$cscCandidates = @(
  'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe',
  'C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe',
  'C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe',
  'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
  'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe',
  'C:\Program Files\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe'
)
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (Test-Path $vswhere) {
  $inst = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath 2>$null
  if ($inst) { $cscCandidates = @("$inst\MSBuild\Current\Bin\Roslyn\csc.exe") + $cscCandidates }
}
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

Write-Output "  Git:                $(if ($hasGit) { 'OK' } else { 'MISSING' })"
Write-Output "  Python 3:           $(if ($pyExe) { "OK ($pyExe)" } else { 'MISSING (install Python 3.10+ or set SVMETAL_PYTHON)' })"
Write-Output "  Roslyn csc.exe:     $(if ($csc) { "OK ($csc)" } else { 'MISSING (install VS 2022 Build Tools)' })"
Write-Output "  Rust cargo.exe:     $(if ($hasCargo) { 'OK' } else { 'Optional unless building reims_vgpu_c.dll locally' })"

# 4. User-Supplied Components Status (NEVER distributed by SVMetal)
Write-Output "`n[4/5] User-Supplied Components (Not Redistributed — See LEGAL-MACOS.md)"
$instDir = Join-Path $coreDir 'work\instance'
$qemuBin = if ($QemuDir) { Join-Path $QemuDir 'bin\qemu-system-x86_64.exe' } else { Join-Path $coreDir 'work\qemu\bin\qemu-system-x86_64.exe' }
$diskCand = if ($GuestDiskPath) { $GuestDiskPath } else { Join-Path $repoRoot 'disks\macOS-Daily.qcow2' }
$userItems = @(
  @{ Name = 'QEMU binary (qemu-reims-vgpu)'; Path = $qemuBin; How = 'Build from pinned commit in core/UPSTREAM-VERSIONS.json via MSYS2' },
  @{ Name = 'OVMF firmware (OVMF_CODE.fd)';  Path = (Join-Path $instDir 'OVMF_CODE.fd'); How = 'Obtain from EDK II / QEMU OVMF package (BSD-2-Clause-Patent)' },
  @{ Name = 'OVMF NVRAM (OVMF_VARS.fd)';     Path = (Join-Path $instDir 'OVMF_VARS.fd'); How = 'Copy writable OVMF_VARS.fd template' },
  @{ Name = 'OpenCore image (opencore.qcow2)'; Path = (Join-Path $instDir 'opencore.qcow2'); How = 'Obtain via Acidanthera OpenCorePkg / Reims tooling (BSD-3-Clause)' },
  @{ Name = 'Licensed macOS virtual disk';   Path = $diskCand; How = 'User-installed licensed macOS .qcow2 (see LEGAL-MACOS.md)' }
)
foreach ($u in $userItems) {
  $st = if (Test-Path $u.Path) { 'PRESENT' } else { 'USER-SUPPLIED (missing)' }
  Write-Output "  [$st] $($u.Name)"
  if ($st -ne 'PRESENT') { Write-Output "      -> $($u.How)" }
}

if ($CheckOnly) {
  Write-Output "`n[CheckOnly] Preflight complete. Re-run without -CheckOnly to build Manager, Tools ISO, and configs."
  exit 0
}

# 5. Automated Build & Local Configuration
Write-Output "`n[5/5] Building First-Party Components & Generating Local Configs"

if ($csc) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $mgrDir 'source\Build-Manager.ps1') -Version 0.2.4
  if ($LASTEXITCODE -ne 0) { throw 'Manager build failed' }
  $mgrExe = Join-Path $mgrDir 'releases\v0.2.4\SVMetalManager.exe'
  $pHub = Start-Process -FilePath $mgrExe -ArgumentList '--hub-self-test' -Wait -PassThru
  if ($pHub.ExitCode -ne 0) { throw "Manager --hub-self-test failed ($($pHub.ExitCode))" }
  Write-Output '  Manager v0.2.4 build + --hub-self-test: PASS'
} else {
  Write-Warning 'Skipping Manager compile (Roslyn csc.exe not installed).'
}

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'tools-iso\Build-ToolsIso.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Tools ISO build failed' }

if ($detectedGpus.Count -gt 0) {
  $chosenUuid = $GpuUuid
  if (-not $chosenUuid -and $NonInteractive) { $chosenUuid = $detectedGpus[0].Uuid }
  if ($chosenUuid) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Configure-Gpu.ps1') -GpuUuid $chosenUuid
  } else {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Configure-Gpu.ps1')
  }
  $gpuCfg = Get-Content -Raw -Encoding UTF8 (Join-Path $coreDir 'config\gpu.json') | ConvertFrom-Json

  # Generate local gitignored manager/configs/manager.json bound to this machine's selected GPU
  $mgrCfgPath = Join-Path $mgrDir 'configs\manager.json'
  if (!(Test-Path $mgrCfgPath)) {
    $mc = Get-Content -Raw -Encoding UTF8 (Join-Path $mgrDir 'configs\manager.example.json') | ConvertFrom-Json
    $mc.svmetalRoot = $repoRoot
    $mc.allowedGpuUuid = [string]$gpuCfg.uuid
    $mc.allowedGpuName = [string]$gpuCfg.name
    $mc.allowedGpuPciId = ([string]$gpuCfg.pci_vendor_device).ToUpper()
    $mc | ConvertTo-Json -Depth 4 | Set-Content -Path $mgrCfgPath -Encoding UTF8
    Write-Output "  Created local manager.json (gitignored) locked to $($gpuCfg.name) ($($gpuCfg.uuid))"
  }

  if ($icd) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Initialize-SVMetalInstance.ps1') `
      -QemuDir $(if ($QemuDir) { $QemuDir } else { Join-Path $coreDir 'work\qemu' }) `
      -InstanceDir $instDir `
      -GuestDiskPath $diskCand
  }
}

if ($BuildCore) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Build-SVMetalCore.ps1') -Jobs $Jobs
  if ($LASTEXITCODE -ne 0) { throw 'Core build failed' }
}

if ($CreateShortcuts -and (Test-Path (Join-Path $mgrDir 'releases\v0.2.4\SVMetalManager.exe'))) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $mgrDir 'source\Create-Shortcuts.ps1') -Version 0.2.4
}

Write-Output "`nSVMetal Setup Complete! See docs\INSTALL-AND-BUILD.md for next steps."
