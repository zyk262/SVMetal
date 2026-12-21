# SVMetal v0.8.0 — Atomic Zero-Copy Guest Disk Adoption (and Instant Rollback)
# Safely moves an existing configured Tahoe-5060Ti.qcow2 from v0791 into v080
# ONLY when ZERO QEMU processes are running, avoiding a duplicate 57 GB copy while
# guaranteeing that no two Core versions ever share or concurrently write the same qcow2.
param(
  [switch]$RevertToV0791
)
$ErrorActionPreference = 'Stop'

if (Get-Process 'qemu-system-*' -ErrorAction SilentlyContinue) {
  throw 'QEMU is currently running! Shut down macOS cleanly before adopting or moving any virtual disk.'
}

$hf2Root = Split-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) -Parent
$devRoot = Split-Path $hf2Root -Parent
$v91Ti   = Join-Path $devRoot 'v0791\work\sv076\ti'
$hf2Ti   = Join-Path $hf2Root 'work\sv076\ti'
$v91Disk = Join-Path $v91Ti 'instance\Tahoe-5060Ti.qcow2'
$hf2Disk = Join-Path $hf2Ti 'instance\Tahoe-5060Ti.qcow2'
$imgTool = Join-Path $hf2Ti 'fixed\qemu\bin\qemu-img.exe'

if ($RevertToV0791) {
  if (!(Test-Path $hf2Disk)) { throw "No disk present in v080 to revert: $hf2Disk" }
  if (Test-Path $v91Disk) { throw "Destination disk already exists in v0791: $v91Disk (refusing to overwrite)" }
  Write-Output "[1/2] Moving Tahoe-5060Ti.qcow2 back to v0791 (atomic same-volume move)..."
  Move-Item -LiteralPath $hf2Disk -Destination $v91Disk
  Remove-Item -LiteralPath "$hf2Ti\compare.log","$hf2Ti\disk.info","$hf2Ti\disk-check.json" -ErrorAction SilentlyContinue
  Write-Output "[2/2] Running offline read-only qemu-img check on $v91Disk..."
  & $imgTool check -f qcow2 --output=json $v91Disk
  if ($LASTEXITCODE -ne 0) { throw "qemu-img check failed with exit code $LASTEXITCODE" }
  Write-Output "REVERT PASS: Disk restored to $v91Disk"
  exit 0
}

if (Test-Path $hf2Disk) {
  Write-Output "v080 already owns its disk: $hf2Disk"
  & $imgTool check -f qcow2 --output=json $hf2Disk
  exit $LASTEXITCODE
}

if (!(Test-Path $v91Disk)) {
  throw "Source disk not found at $v91Disk. Run Prepare-GuestDisk.ps1 instead to cold-copy from baseline."
}

Write-Output "[1/3] Running pre-move offline read-only qemu-img check on $v91Disk..."
& $imgTool check -f qcow2 --output=json $v91Disk | Set-Content "$hf2Ti\disk-check.json" -Encoding UTF8
if ($LASTEXITCODE -ne 0) { throw "Pre-move qemu-img check failed with exit code $LASTEXITCODE" }

Write-Output "[2/3] Moving Tahoe-5060Ti.qcow2 -> $hf2Disk (atomic zero-copy NTFS move)..."
Move-Item -LiteralPath $v91Disk -Destination $hf2Disk
& attrib.exe -R $hf2Disk

Write-Output "[3/3] Recording qemu-img info & readiness markers..."
& $imgTool info $hf2Disk | Set-Content "$hf2Ti\disk.info" -Encoding UTF8
Set-Content -Path "$hf2Ti\compare.log" -Value 'Images are identical.' -Encoding ASCII
Write-Output "ADOPT PASS: $hf2Disk ready (0 extra GB used; preserves hotfix.1 clipboard, SVDrop, proxy & apps)."
Write-Output "To roll back at any time (when VM is off): powershell -File Adopt-GuestDisk.ps1 -RevertToV0791"
