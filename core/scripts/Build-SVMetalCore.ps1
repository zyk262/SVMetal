# SVMetal Core v0.8.2 — Reproducible Upstream Source Fetch, Smart Patch Apply, and Build Orchestrator
# - Pins exact upstream commits for steelbrain/reims-vgpu, steelbrain/metal2vulkan, and steelbrain/qemu-reims-vgpu.
# - Automatically detects if an upstream-submitted PR patch (PR-01, PR-02, PR-03) is already merged upstream
#   via `git apply --reverse --check` and safely skips duplicate application.
param(
  [string]$BuildRoot = '',
  [int]$Jobs = 4,
  [switch]$VerifyPatchesOnly,
  [switch]$SkipQemuSync
)
$ErrorActionPreference = 'Stop'

$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$manifest = Get-Content -Raw -Encoding UTF8 (Join-Path $coreRoot 'UPSTREAM-VERSIONS.json') | ConvertFrom-Json
if (-not $BuildRoot) { $BuildRoot = Join-Path $repoRoot '.build\upstream' }

if (-not (Get-Command git.exe -ErrorAction SilentlyContinue)) {
  throw 'git.exe is required on PATH.'
}

function Sync-Repo([string]$Url, [string]$Commit, [string]$DestDir) {
  if (!(Test-Path (Join-Path $DestDir '.git'))) {
    New-Item -ItemType Directory -Path (Split-Path $DestDir -Parent) -Force | Out-Null
    Write-Output "Cloning $Url -> $DestDir"
    & git clone --no-checkout $Url $DestDir
    if ($LASTEXITCODE -ne 0) { throw "git clone failed for $Url" }
  } else {
    & git -C $DestDir fetch origin
  }
  & git -C $DestDir config core.autocrlf false
  & git -C $DestDir checkout --force $Commit
  if ($LASTEXITCODE -ne 0) { throw "git checkout $Commit failed in $DestDir" }
  & git -C $DestDir reset --hard $Commit
  & git -C $DestDir clean -fdx
  $actual = (& git -C $DestDir rev-parse HEAD).Trim()
  if ($actual -notlike "$Commit*") { throw "Commit mismatch in $DestDir: expected $Commit, got $actual" }
  Write-Output "Pinned $DestDir @ $actual"
}

function Apply-PatchEntries([string]$RepoDir, $PatchEntries) {
  foreach ($entry in @($PatchEntries)) {
    $rel = if ($entry -is [string]) { $entry } else { [string]$entry.path }
    $pr  = if ($entry -is [string]) { '' } else { [string]$entry.upstream_pr }
    $skipMerged = if ($entry -is [string]) { $false } else { [bool]$entry.skip_if_already_applied }
    $full = Join-Path $repoRoot $rel
    if (!(Test-Path $full)) { throw "Missing patch file: $full" }
    $sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $full).Hash.ToLower().Substring(0, 12)

    # Check if already present in upstream (e.g., after PR-01/PR-02/PR-03 merges)
    if ($skipMerged) {
      & git -C $RepoDir apply --ignore-whitespace --reverse --check $full 2>$null
      if ($LASTEXITCODE -eq 0) {
        Write-Output "Patch SKIP (already merged upstream $pr): $rel [$sha]"
        continue
      }
    }

    & git -C $RepoDir apply --ignore-whitespace --check $full
    if ($LASTEXITCODE -ne 0) { throw "git apply --check failed for $rel" }
    if (-not $VerifyPatchesOnly) {
      & git -C $RepoDir apply --ignore-whitespace $full
      if ($LASTEXITCODE -ne 0) { throw "git apply failed for $rel" }
      Write-Output "Patch APPLIED: $rel [$sha]"
    } else {
      Write-Output "Patch VERIFIED: $rel [$sha]"
    }
  }
}

$reimsDir = Join-Path $BuildRoot 'reims-vgpu'
$m2vDir   = Join-Path $BuildRoot 'metal2vulkan'
$qemuDir  = Join-Path $BuildRoot 'qemu-reims-vgpu'

Sync-Repo $manifest.upstream.reims_vgpu.repository $manifest.upstream.reims_vgpu.pinned_commit $reimsDir
Apply-PatchEntries $reimsDir $manifest.upstream.reims_vgpu.patches

Sync-Repo $manifest.upstream.metal2vulkan.repository $manifest.upstream.metal2vulkan.latest_audited_commit $m2vDir
Apply-PatchEntries $m2vDir $manifest.upstream.metal2vulkan.patches_for_latest_upstream

if ($VerifyPatchesOnly) {
  Write-Output 'VERIFY_PATCHES_ONLY PASS: all pinned upstream commits and patches verified cleanly.'
  exit 0
}

if (-not (Get-Command cargo.exe -ErrorAction SilentlyContinue)) {
  throw 'Rust toolchain (cargo.exe) is required to build reims_vgpu_c.dll. Install via https://rustup.rs/'
}

Write-Output "Building reims-vgpu-c (release, -j $Jobs)..."
# Prefer matching VS 18/2026 or VS 2022 CMake so sdl3-sys never fails with a mismatched Visual Studio generator
$cmakeDirs = @(
  'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin',
  'C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin',
  'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin',
  'C:\Program Files\CMake\bin'
) | Where-Object { Test-Path $_ }
if ($cmakeDirs.Count -gt 0) { $env:PATH = "$($cmakeDirs -join ';');$env:PATH" }

Push-Location $reimsDir
try {
  & cargo build -j $Jobs --release -p reims-vgpu-c
  if ($LASTEXITCODE -ne 0) { throw "cargo build -p reims-vgpu-c failed ($LASTEXITCODE)" }
} finally {
  Pop-Location
}

$dllOut = Join-Path $reimsDir 'target\release\reims_vgpu_c.dll'
if (!(Test-Path $dllOut)) { throw "Expected output not found: $dllOut" }
$dllSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $dllOut).Hash.ToLower()
Write-Output "BUILT reims_vgpu_c.dll ($((Get-Item $dllOut).Length) bytes, sha256=$dllSha)"

$qemuBin = Join-Path $coreRoot 'work\qemu\bin'
if (Test-Path $qemuBin) {
  Copy-Item $dllOut (Join-Path $qemuBin 'reims_vgpu_c.dll') -Force
  Write-Output "Deployed reims_vgpu_c.dll -> $qemuBin\reims_vgpu_c.dll"
}

if (-not $SkipQemuSync) {
  Sync-Repo $manifest.upstream.qemu_reims_vgpu.repository $manifest.upstream.qemu_reims_vgpu.pinned_commit $qemuDir
  Write-Output "QEMU source pinned at $qemuDir (zero C patches required). Build via upstream steelbrain/reims-vgpu MSYS2 instructions and place qemu-system-x86_64.exe under core\work\qemu\bin\."
}
