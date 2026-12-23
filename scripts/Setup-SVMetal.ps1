# SVMetal One-Stop Windows 11 Environment Check, Build & Deployment Assistant
# Works on any fresh Windows 11 x64 host — zero personal paths, zero hardcoded GPU UUIDs,
# zero macOS images or Apple keys bundled. Supports spaces, Unicode paths, and non-C drives.
param(
  [switch]$CheckOnly,
  [switch]$NonInteractive,
  [switch]$BuildCore,
  [switch]$CreateShortcuts,
  [switch]$Force,
  [switch]$AllowNoGpu,
  [string]$GpuUuid = '',
  [string]$QemuDir = '',
  [string]$GuestDiskPath = '',
  [int]$MemoryMiB = 32768,
  [int]$CpuCores = 8,
  [int]$Jobs = 4
)
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path $PSScriptRoot -Parent
$coreDir  = Join-Path $repoRoot 'core'
$mgrDir   = Join-Path $repoRoot 'manager'

Write-Output '=================================================================='
Write-Output '  SVMetal Setup & Preflight Assistant (Core v0.8.4.1-alpha.1 + Manager v0.2.6)'
Write-Output '=================================================================='
Write-Output "Repository Root: $repoRoot"

# 1. Host OS, CPU Virtualization & WHPX Check
$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$totalRamGiB = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
$freeRamGiB  = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
$vmGiB       = [math]::Ceiling($MemoryMiB / 1024.0)
$reqPhysGiB  = [math]::Max(6.0, $vmGiB + 10.0)
$reqCommitGiB = [math]::Max(8.0, $vmGiB + 12.0)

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
Write-Output ("  Memory:             {0} GiB free / {1} GiB total ({2} GiB VM requires >= {3:F0} GiB phys / >= {4:F0} GiB commit)" -f $freeRamGiB, $totalRamGiB, $vmGiB, $reqPhysGiB, $reqCommitGiB)
Write-Output "  WHPX Feature:       $whpxState"

# 2. GPU & NVIDIA Vulkan ICD Discovery (no hardcoded GPU!)
Write-Output "`n[2/5] NVIDIA GPU & Vulkan ICD Detection"
$nvidiaSmi = Join-Path $env:SystemRoot 'System32\nvidia-smi.exe'
if (!(Test-Path -LiteralPath $nvidiaSmi)) {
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
$driverStore = Join-Path $env:SystemRoot 'System32\DriverStore\FileRepository'
$icd = Get-ChildItem -LiteralPath $driverStore -Filter 'nv-vk64.json' -Recurse -ErrorAction SilentlyContinue |
  Sort-Object LastWriteTime -Descending | Select-Object -First 1
Write-Output "  NVIDIA Vulkan ICD:  $(if ($icd) { $icd.FullName } else { 'NOT FOUND' })"

# 3. Toolchain Discovery (no hardcoded C:\Windows or single VS version)
Write-Output "`n[3/5] Build & Runtime Dependencies"
$hasGit = [bool](Get-Command git.exe -ErrorAction SilentlyContinue)
$pyExe = if ($env:SVMETAL_PYTHON -and (Test-Path -LiteralPath $env:SVMETAL_PYTHON)) { $env:SVMETAL_PYTHON } else {
  $c = Get-Command python.exe -ErrorAction SilentlyContinue
  if ($c) { $c.Source } else { '' }
}
$hasCargo = [bool](Get-Command cargo.exe -ErrorAction SilentlyContinue)
$hasGo    = [bool](Get-Command go.exe -ErrorAction SilentlyContinue)
$cscCandidates = @(
  "${env:ProgramFiles}\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\Roslyn\csc.exe",
  "${env:ProgramFiles}\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\Roslyn\csc.exe",
  "${env:ProgramFiles}\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\Roslyn\csc.exe",
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\18\BuildTools\MSBuild\Current\Bin\Roslyn\csc.exe",
  "${env:ProgramFiles}\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe"
)
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (Test-Path -LiteralPath $vswhere) {
  $inst = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath 2>$null
  if ($inst) { $cscCandidates = @((Join-Path $inst 'MSBuild\Current\Bin\Roslyn\csc.exe')) + $cscCandidates }
}
$csc = $cscCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
$mgrExe = Join-Path $mgrDir 'releases\v0.2.6\SVMetalManager.exe'
$toolsIso = Join-Path $coreDir 'tools-iso\svmetal-tools-v0841.iso'
$tproxyExe = Join-Path $coreDir 'work\svnet_tproxy.exe'

Write-Output "  Git:                $(if ($hasGit) { 'OK' } else { 'MISSING (install Git for Windows)' })"
Write-Output "  Python 3:           $(if ($pyExe) { "OK ($pyExe)" } else { 'MISSING (install Python 3.10+ or set SVMETAL_PYTHON)' })"
Write-Output "  Roslyn csc.exe:     $(if ($csc) { "OK ($csc)" } else { 'MISSING (install VS 2022/2026 Build Tools or download prebuilt Manager ZIP)' })"
Write-Output "  Rust cargo.exe:     $(if ($hasCargo) { 'OK' } else { 'Optional unless building reims_vgpu_c.dll locally (-BuildCore)' })"
Write-Output "  Go go.exe:          $(if ($hasGo) { 'OK' } else { 'Optional unless building svnet_tproxy.exe for Global Transparent Proxy' })"

# 4. User-Supplied Components & 4-Stage Readiness Assessment
Write-Output "`n[4/5] Readiness Breakdown (Environment / Build / Firmware / Guest)"
$instDir  = Join-Path $coreDir 'work\instance'
$qemuRoot = if ($QemuDir) { $QemuDir } else { Join-Path $coreDir 'work\qemu' }
$qemuBin  = Join-Path $qemuRoot 'bin\qemu-system-x86_64.exe'
$reimsDll = Join-Path $qemuRoot 'bin\reims_vgpu_c.dll'
$ovmfCode = Join-Path $instDir 'OVMF_CODE.fd'
$ovmfVars = Join-Path $instDir 'OVMF_VARS.fd'
$openCore = Join-Path $instDir 'opencore.qcow2'
$romFound = [bool](Get-ChildItem -LiteralPath $instDir -Filter 'ReimsGraphics*.rom' -ErrorAction SilentlyContinue | Select-Object -First 1)
$diskCand = if ($GuestDiskPath) { $GuestDiskPath } else { Join-Path $repoRoot 'disks\macOS-Daily.qcow2' }
$gpuJson  = Join-Path $coreDir 'config\gpu.json'
$argsJson = Join-Path $coreDir 'scripts\args.json'
$vmToml   = Join-Path $instDir 'vm.toml'
$profJson = Join-Path $coreDir 'scripts\profile.json'
$nvCmd    = Join-Path $coreDir 'scripts\NVIDIA-Mode.cmd'

$userItems = @(
  @{ Name = 'QEMU binary (qemu-reims-vgpu)';  Path = $qemuBin;  How = 'Build from pinned commit in core/UPSTREAM-VERSIONS.json via MSYS2' },
  @{ Name = 'Reims DLL (reims_vgpu_c.dll)';   Path = $reimsDll; How = 'Run Setup-SVMetal.ps1 -BuildCore (or core/scripts/Build-SVMetalCore.ps1)' },
  @{ Name = 'OVMF firmware (OVMF_CODE.fd)';   Path = $ovmfCode; How = 'Obtain from EDK II / QEMU OVMF package (BSD-2-Clause-Patent)' },
  @{ Name = 'OVMF NVRAM (OVMF_VARS.fd)';      Path = $ovmfVars; How = 'Copy writable OVMF_VARS.fd template into core\work\instance\' },
  @{ Name = 'OpenCore image (opencore.qcow2)';Path = $openCore; How = 'Obtain via Acidanthera OpenCorePkg / Reims tooling (BSD-3-Clause)' },
  @{ Name = 'Licensed macOS virtual disk';    Path = $diskCand; How = 'User-installed licensed macOS .qcow2 (see LEGAL-MACOS.md)' }
)
foreach ($u in $userItems) {
  $st = if (Test-Path -LiteralPath $u.Path) { 'PRESENT' } else { 'USER-SUPPLIED (missing)' }
  Write-Output "  [$st] $($u.Name)"
  if ($st -ne 'PRESENT') { Write-Output "      -> $($u.How)" }
}

$envBlockers = @()
if (-not $hasGit) { $envBlockers += 'Missing git.exe' }
if (-not $pyExe)  { $envBlockers += 'Missing Python 3 (python.exe / SVMETAL_PYTHON)' }
if (-not $csc -and !(Test-Path -LiteralPath $mgrExe)) { $envBlockers += 'Missing Roslyn csc.exe (and no prebuilt SVMetalManager.exe)' }
if (-not $AllowNoGpu) {
  if ($detectedGpus.Count -eq 0) { $envBlockers += 'No NVIDIA GPU detected via nvidia-smi.exe' }
  if (-not $icd) { $envBlockers += 'NVIDIA Vulkan ICD manifest (nv-vk64.json) not found in DriverStore' }
}
if ($BuildCore -and -not $hasCargo) { $envBlockers += 'Missing Rust cargo.exe required by -BuildCore' }

$stageEnv      = ($envBlockers.Count -eq 0)
$stageBuild    = (Test-Path -LiteralPath $mgrExe) -and (Test-Path -LiteralPath $toolsIso) -and (Test-Path -LiteralPath $nvCmd)
$stageFirmware = $stageEnv -and (Test-Path -LiteralPath $qemuBin) -and (Test-Path -LiteralPath $reimsDll) -and (Test-Path -LiteralPath $ovmfCode) -and (Test-Path -LiteralPath $ovmfVars) -and $romFound -and (Test-Path -LiteralPath $gpuJson) -and (Test-Path -LiteralPath $argsJson) -and (Test-Path -LiteralPath $vmToml) -and (Test-Path -LiteralPath $profJson)
$oskReady = $false
if (Test-Path -LiteralPath $argsJson) {
  $rawArgs = Get-Content -Raw -Encoding UTF8 -LiteralPath $argsJson
  $oskReady = ($rawArgs -notmatch 'REPLACE_WITH_YOUR_APPLE_SMC_OSK')
}
$stageGuest = $stageFirmware -and (Test-Path -LiteralPath $openCore) -and (Test-Path -LiteralPath $diskCand) -and $oskReady

Write-Output "`n  Stage Summary:"
Write-Output "    1. Environment Ready: $(if ($stageEnv) { 'PASS' } else { 'FAIL (' + ($envBlockers -join '; ') + ')' })"
Write-Output "    2. Build Ready:       $(if ($stageBuild) { 'PASS' } else { 'PENDING (run Setup-SVMetal.ps1 without -CheckOnly)' })"
Write-Output "    3. Firmware Ready:    $(if ($stageFirmware) { 'PASS' } else { 'PENDING (requires QEMU + reims_vgpu_c.dll + OVMF + Reims ROM + configs)' })"
Write-Output "    4. Guest Ready:       $(if ($stageGuest) { 'PASS' } else { 'PENDING (requires OpenCore + licensed macOS .qcow2 + Apple SMC OSK)' })"

if ($CheckOnly) {
  if (-not $stageEnv) {
    [Console]::Error.WriteLine("[CheckOnly] FAILED — missing mandatory host dependencies: " + ($envBlockers -join '; '))
    exit 2
  }
  Write-Output "`n[CheckOnly] Environment preflight PASSED. Re-run without -CheckOnly to build Manager, Tools ISO, and configs."
  exit 0
}

if (-not $stageEnv) {
  throw ("Environment preflight failed: " + ($envBlockers -join '; '))
}

# 5. Automated Build & Local Configuration (idempotent — preserves existing configs unless -Force)
Write-Output "`n[5/5] Building First-Party Components & Generating Local Configs"

if ($csc) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $mgrDir 'source\Build-Manager.ps1') -Version 0.2.6
  if ($LASTEXITCODE -ne 0) { throw 'Manager build failed' }
  $pHub = Start-Process -FilePath $mgrExe -ArgumentList '--hub-self-test' -Wait -PassThru
  if ($pHub.ExitCode -ne 0) { throw "Manager --hub-self-test failed ($($pHub.ExitCode))" }
  Write-Output '  Manager v0.2.6 build + --hub-self-test: PASS'
} else {
  Write-Warning 'Skipping Manager compile (Roslyn csc.exe not installed; using prebuilt binary).'
}

& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'tools-iso\Build-ToolsIso.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Tools ISO build failed' }

if ($hasGo) {
  $npBuild = Join-Path $coreDir 'services\netproxy\Build-NetProxy.ps1'
  if (Test-Path -LiteralPath $npBuild) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $npBuild -OutExe $tproxyExe
    if ($LASTEXITCODE -ne 0) { throw 'svnet_tproxy.exe build failed' }
  }
} else {
  Write-Output '  [INFO] Go not installed; skipping svnet_tproxy.exe build (standard QEMU NAT remains available).'
}

if ($detectedGpus.Count -gt 0) {
  if ($Force -or !(Test-Path -LiteralPath $gpuJson)) {
    $chosenUuid = $GpuUuid
    if (-not $chosenUuid -and $NonInteractive) { $chosenUuid = $detectedGpus[0].Uuid }
    if ($chosenUuid) {
      & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Configure-Gpu.ps1') -GpuUuid $chosenUuid
    } else {
      & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Configure-Gpu.ps1')
    }
    if ($LASTEXITCODE -ne 0) { throw 'Configure-Gpu.ps1 failed' }
  } else {
    Write-Output "  [KEEP]  Existing gpu.json preserved (pass -Force to overwrite): $gpuJson"
  }
  $gpuCfg = Get-Content -Raw -Encoding UTF8 -LiteralPath $gpuJson | ConvertFrom-Json

  # Generate local gitignored manager/configs/manager.json bound to this machine's selected GPU
  $mgrCfgPath = Join-Path $mgrDir 'configs\manager.json'
  if ($Force -or !(Test-Path -LiteralPath $mgrCfgPath)) {
    $mc = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $mgrDir 'configs\manager.example.json') | ConvertFrom-Json
    $mc.svmetalRoot = $repoRoot
    $mc.allowedGpuUuid = [string]$gpuCfg.uuid
    $mc.allowedGpuName = [string]$gpuCfg.name
    $mc.allowedGpuPciId = ([string]$gpuCfg.pci_vendor_device).ToUpper()
    [System.IO.File]::WriteAllText($mgrCfgPath, (($mc | ConvertTo-Json -Depth 4) + "`r`n"), [System.Text.UTF8Encoding]::new($false))
    Write-Output "  [WRITE] Created local manager.json (gitignored) locked to $($gpuCfg.name) ($($gpuCfg.uuid))"
  } else {
    Write-Output "  [KEEP]  Existing manager.json preserved (pass -Force to overwrite): $mgrCfgPath"
  }

  if ($icd) {
    $initArgs = @(
      '-NoProfile', '-ExecutionPolicy', 'Bypass',
      '-File', (Join-Path $coreDir 'scripts\Initialize-SVMetalInstance.ps1'),
      '-QemuDir', $qemuRoot,
      '-InstanceDir', $instDir,
      '-GuestDiskPath', $diskCand,
      '-CpuCores', [string]$CpuCores,
      '-MemoryMiB', [string]$MemoryMiB
    )
    if ($Force) { $initArgs += '-Force' }
    & powershell @initArgs
    if ($LASTEXITCODE -ne 0) { throw 'Initialize-SVMetalInstance.ps1 failed' }
  }
}

if ($BuildCore) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $coreDir 'scripts\Build-SVMetalCore.ps1') -Jobs $Jobs
  if ($LASTEXITCODE -ne 0) { throw 'Core build failed' }
}

if ($CreateShortcuts -and (Test-Path -LiteralPath $mgrExe)) {
  & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $mgrDir 'source\Create-Shortcuts.ps1') -Version 0.2.6
  if ($LASTEXITCODE -ne 0) { throw 'Create-Shortcuts.ps1 failed' }
}

Write-Output "`nSVMetal Setup Complete! See docs\INSTALL-AND-BUILD.md for next steps."
