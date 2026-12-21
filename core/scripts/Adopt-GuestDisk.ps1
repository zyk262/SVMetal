# SVMetal Core — Generic Offline Guest Disk Adoption & Verification Helper
# Safely registers an existing user-owned .qcow2 macOS disk into disks\disks.json
# ONLY when no SVMetal QEMU session is active and the source path is not in a protected read-only area.
param(
  [Parameter(Mandatory = $true)]
  [string]$SourceDiskPath,
  [string]$DiskId = 'daily-macos',
  [string]$DisplayName = 'Daily macOS Disk',
  [switch]$MoveToDiskPool,
  [switch]$CreateSnapshot
)
$ErrorActionPreference = 'Stop'

$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$workDir  = Join-Path $coreRoot 'work'
$poolDir  = Join-Path $repoRoot 'disks'
$regPath  = Join-Path $poolDir 'disks.json'

# Refuse if an active SVMetal session is running
$sessPath = Join-Path $workDir 'active-session.json'
if (Test-Path -LiteralPath $sessPath) {
  try {
    $s = Get-Content -Raw -Encoding UTF8 -LiteralPath $sessPath | ConvertFrom-Json
    if ([int]$s.qemu_pid -gt 0 -and (Get-Process -Id ([int]$s.qemu_pid) -ErrorAction SilentlyContinue)) {
      throw "SVMetal QEMU session $($s.session_id) (PID=$($s.qemu_pid)) is active! Shut down macOS cleanly before touching any virtual disk."
    }
  } catch [System.Management.Automation.RuntimeException] { throw } catch {}
}

$srcFull = [System.IO.Path]::GetFullPath($SourceDiskPath)
if (!(Test-Path -LiteralPath $srcFull)) { throw "Source disk not found: $srcFull" }
if ($srcFull -match '\\baseline\\|\\archives\\|\\evidence\\|^G:\\') {
  throw "Refused protected read-only disk path: $srcFull"
}

# Verify QCOW2 magic header ('QFI\xfb')
$hdr = [byte[]]::new(4)
$fs = [System.IO.File]::OpenRead($srcFull)
try { $read = $fs.Read($hdr, 0, 4) } finally { $fs.Dispose() }
if ($read -lt 4 -or $hdr[0] -ne 0x51 -or $hdr[1] -ne 0x46 -or $hdr[2] -ne 0x49 -or $hdr[3] -ne 0xFB) {
  throw "File is not a valid QCOW2 image (missing QFI header): $srcFull"
}

$qemuImg = Join-Path $workDir 'qemu\bin\qemu-img.exe'
if (Test-Path -LiteralPath $qemuImg) {
  Write-Output "[1/3] Running offline read-only qemu-img check on $srcFull..."
  $chkOut = & $qemuImg check -f qcow2 --output=json $srcFull
  if ($LASTEXITCODE -ne 0) { throw "Offline qemu-img check failed ($LASTEXITCODE): $chkOut" }
  New-Item -ItemType Directory -Path $workDir -Force | Out-Null
  [System.IO.File]::WriteAllText((Join-Path $workDir 'disk-check.json'), ($chkOut -join "`r`n"), [System.Text.UTF8Encoding]::new($false))
} else {
  Write-Warning "qemu-img.exe not found at $qemuImg; skipping offline qemu-img check."
}

$targetDisk = $srcFull
New-Item -ItemType Directory -Path $poolDir -Force | Out-Null
if ($MoveToDiskPool) {
  $dest = Join-Path $poolDir 'macOS-Daily.qcow2'
  if ((Test-Path -LiteralPath $dest) -and ($dest -ne $srcFull)) {
    throw "Destination disk already exists: $dest (refusing to overwrite)"
  }
  if ($dest -ne $srcFull) {
    Write-Output "[2/3] Moving $srcFull -> $dest..."
    Move-Item -LiteralPath $srcFull -Destination $dest
  }
  $targetDisk = $dest
}

if ($CreateSnapshot -and (Test-Path -LiteralPath $qemuImg)) {
  $snapName = 'pre-adopt-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
  Write-Output "Creating offline QCOW2 snapshot '$snapName'..."
  & $qemuImg snapshot -c $snapName $targetDisk
  if ($LASTEXITCODE -ne 0) { throw "qemu-img snapshot failed ($LASTEXITCODE)" }
}

Write-Output "[3/3] Updating unified disk registry $regPath..."
$reg = [ordered]@{
  activeDailyDiskId = $DiskId
  disks = @(
    [ordered]@{
      id = $DiskId
      displayName = $DisplayName
      path = $targetDisk
      format = 'qcow2'
      role = 'daily'
      read_only = $false
      compatibleCores = @('v0.8.2')
      notes = 'User-registered daily macOS disk'
    }
  )
}
[System.IO.File]::WriteAllText($regPath, (($reg | ConvertTo-Json -Depth 5) + "`r`n"), [System.Text.UTF8Encoding]::new($false))
Write-Output "ADOPT PASS: Registered $targetDisk as active disk '$DiskId'."
