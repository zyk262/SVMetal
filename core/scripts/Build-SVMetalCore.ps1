# SVMetal Core v0.8.4.1 — Reproducible Upstream Source Fetch, Sequential Patch Verification & Build Orchestrator
# - Pins exact upstream commits for steelbrain/reims-vgpu, steelbrain/metal2vulkan, and steelbrain/qemu-reims-vgpu.
# - Verifies stacked patches sequentially in an isolated temporary worktree so stacked hunks (0001 -> 0002 -> 0003)
#   are genuinely validated in order instead of independently against an unpatched base.
# - Wires pinned local metal2vulkan into Cargo build via generated --config [patch."..."] TOML and writes build-provenance.json.
# - Optionally builds svnet_tproxy.exe (Go transparent proxy gateway) when go.exe is available.
param(
  [string]$BuildRoot = '',
  [int]$Jobs = 4,
  [switch]$VerifyPatchesOnly,
  [switch]$SkipQemuSync,
  [switch]$SkipNetProxy
)
$ErrorActionPreference = 'Stop'

$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $coreRoot 'UPSTREAM-VERSIONS.json') | ConvertFrom-Json
if (-not $BuildRoot) { $BuildRoot = Join-Path $repoRoot '.build\upstream' }

if (-not (Get-Command git.exe -ErrorAction SilentlyContinue)) {
  throw 'git.exe is required on PATH.'
}

function Invoke-Git([string[]]$GitArgs, [switch]$AllowFail) {
  $prevEap = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try {
    & git @GitArgs
    $rc = $LASTEXITCODE
  } finally {
    $ErrorActionPreference = $prevEap
  }
  if (-not $AllowFail -and $rc -ne 0) {
    throw "git $($GitArgs -join ' ') failed with exit code $rc"
  }
  return $rc
}

function Sync-Repo([string]$Url, [string]$Commit, [string]$DestDir) {
  if (!(Test-Path -LiteralPath (Join-Path $DestDir '.git'))) {
    New-Item -ItemType Directory -Path $DestDir -Force | Out-Null
    Write-Host "Initializing shallow repo $Url @ $Commit -> $DestDir"
    [void](Invoke-Git @('-C', $DestDir, 'init', '-q'))
    [void](Invoke-Git @('-C', $DestDir, 'remote', 'add', 'origin', $Url))
    [void](Invoke-Git @('-C', $DestDir, 'config', 'core.autocrlf', 'false'))
    $rcFetch = Invoke-Git @('-C', $DestDir, 'fetch', '--depth', '1', 'origin', $Commit) -AllowFail
    if ($rcFetch -ne 0) {
      Write-Warning "Shallow SHA fetch failed for $Url; falling back to full fetch..."
      [void](Invoke-Git @('-C', $DestDir, 'fetch', 'origin'))
    }
  } else {
    [void](Invoke-Git @('-C', $DestDir, 'config', 'core.autocrlf', 'false'))
    $prevEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $have = (& git -C $DestDir cat-file -t $Commit 2>$null)
    $haveRc = $LASTEXITCODE
    $ErrorActionPreference = $prevEap
    if ($haveRc -ne 0 -or $have -ne 'commit') {
      $rcFetch = Invoke-Git @('-C', $DestDir, 'fetch', '--depth', '1', 'origin', $Commit) -AllowFail
      if ($rcFetch -ne 0) { [void](Invoke-Git @('-C', $DestDir, 'fetch', 'origin')) }
    }
  }
  [void](Invoke-Git @('-C', $DestDir, 'checkout', '--force', $Commit))
  [void](Invoke-Git @('-C', $DestDir, 'reset', '--hard', $Commit))
  [void](Invoke-Git @('-C', $DestDir, 'clean', '-fdx'))
  $actual = (& git -C $DestDir rev-parse HEAD).Trim()
  if ($actual -notlike "$Commit*") { throw "Commit mismatch in ${DestDir}: expected $Commit, got $actual" }
  Write-Host "Pinned $DestDir @ $actual"
  return $actual
}

function Apply-PatchStack([string]$RepoDir, $PatchEntries, [switch]$IsolatedVerifyOnly) {
  $targetDir = $RepoDir
  $tempWorktree = ''
  if ($IsolatedVerifyOnly) {
    $tempWorktree = Join-Path ([System.IO.Path]::GetTempPath()) ("svmetal-patch-verify-" + [Guid]::NewGuid().ToString('N').Substring(0, 10))
    [void](Invoke-Git @('-C', $RepoDir, 'worktree', 'add', '--detach', '--force', $tempWorktree, 'HEAD'))
    [void](Invoke-Git @('-C', $tempWorktree, 'config', 'core.autocrlf', 'false'))
    $targetDir = $tempWorktree
  }

  $appliedRecords = @()
  try {
    foreach ($entry in @($PatchEntries)) {
      $rel = if ($entry -is [string]) { $entry } else { [string]$entry.path }
      $pr  = if ($entry -is [string]) { '' } else { [string]$entry.upstream_pr }
      $skipMerged = if ($entry -is [string]) { $false } else { [bool]$entry.skip_if_already_applied }
      $full = Join-Path $repoRoot $rel
      if (!(Test-Path -LiteralPath $full)) { throw "Missing patch file: $full" }
      $shaFull = (Get-FileHash -Algorithm SHA256 -LiteralPath $full).Hash.ToLower()
      $shaShort = $shaFull.Substring(0, 12)

      # Check if already present in upstream (e.g., after PR-01/PR-02/PR-03 merges)
      if ($skipMerged) {
        $prevEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
        & git -C $targetDir apply --ignore-whitespace --reverse --check $full 2>$null | Out-Null
        $revRc = $LASTEXITCODE
        $ErrorActionPreference = $prevEap
        if ($revRc -eq 0) {
          Write-Host "Patch SKIP (already merged upstream $pr): $rel [$shaShort]"
          $appliedRecords += [ordered]@{ path = $rel; sha256 = $shaFull; status = 'skipped_already_upstream' }
          continue
        }
      }

      [void](Invoke-Git @('-C', $targetDir, 'apply', '--ignore-whitespace', '--check', $full))
      # Apply onto the working tree so subsequent stacked patches (e.g., 0003 on top of 0001) are validated against real state!
      [void](Invoke-Git @('-C', $targetDir, 'apply', '--ignore-whitespace', $full))
      if ($IsolatedVerifyOnly) {
        Write-Host "Patch STACK-VERIFIED: $rel [$shaShort]"
        $appliedRecords += [ordered]@{ path = $rel; sha256 = $shaFull; status = 'verified_in_stack' }
      } else {
        Write-Host "Patch APPLIED: $rel [$shaShort]"
        $appliedRecords += [ordered]@{ path = $rel; sha256 = $shaFull; status = 'applied' }
      }
    }
    return $appliedRecords
  } finally {
    if ($tempWorktree) {
      [void](Invoke-Git @('-C', $RepoDir, 'worktree', 'remove', '--force', $tempWorktree) -AllowFail)
      if (Test-Path -LiteralPath $tempWorktree) { Remove-Item -LiteralPath $tempWorktree -Recurse -Force -ErrorAction SilentlyContinue }
    }
  }
}

$reimsDir = Join-Path $BuildRoot 'reims-vgpu'
$m2vDir   = Join-Path $BuildRoot 'metal2vulkan'
$qemuDir  = Join-Path $BuildRoot 'qemu-reims-vgpu'

$reimsHead = Sync-Repo $manifest.upstream.reims_vgpu.repository $manifest.upstream.reims_vgpu.pinned_commit $reimsDir
$reimsPatchRecords = Apply-PatchStack $reimsDir $manifest.upstream.reims_vgpu.patches -IsolatedVerifyOnly:$VerifyPatchesOnly

if ($VerifyPatchesOnly) {
  # Verify latest-upstream PR-01/PR-02 patches on metal2vulkan@latest_audited_commit as well
  $m2vLatestHead = Sync-Repo $manifest.upstream.metal2vulkan.repository $manifest.upstream.metal2vulkan.latest_audited_commit $m2vDir
  [void](Apply-PatchStack $m2vDir $manifest.upstream.metal2vulkan.patches_for_latest_upstream -IsolatedVerifyOnly)
  $qemuSummary = 'skipped'
  if (-not $SkipQemuSync -and $manifest.upstream.qemu_reims_vgpu.patches -and @($manifest.upstream.qemu_reims_vgpu.patches).Count -gt 0) {
    $qemuHead = Sync-Repo $manifest.upstream.qemu_reims_vgpu.repository $manifest.upstream.qemu_reims_vgpu.pinned_commit $qemuDir
    [void](Apply-PatchStack $qemuDir $manifest.upstream.qemu_reims_vgpu.patches -IsolatedVerifyOnly)
    $qemuSummary = $qemuHead
  }
  Write-Output "VERIFY_PATCHES_ONLY PASS: sequential patch stacks verified cleanly (reims=$reimsHead, m2v_latest=$m2vLatestHead, qemu=$qemuSummary)."
  exit 0
}

# For actual Cargo build, pin metal2vulkan to the exact commit expected by reims-vgpu's Cargo.toml
# and wire it explicitly via Cargo --config [patch."https://github.com/steelbrain/metal2vulkan"]
$m2vPinned = if ($manifest.upstream.metal2vulkan.pinned_commit_for_reims) {
  [string]$manifest.upstream.metal2vulkan.pinned_commit_for_reims
} else {
  [string]$manifest.upstream.metal2vulkan.baseline_commit_used_in_v082_dll
}
$m2vHead = Sync-Repo $manifest.upstream.metal2vulkan.repository $m2vPinned $m2vDir
$m2vPatchRecords = Apply-PatchStack $m2vDir $manifest.upstream.metal2vulkan.patches_for_reims_pinned

if (-not (Get-Command cargo.exe -ErrorAction SilentlyContinue)) {
  throw 'Rust toolchain (cargo.exe) is required to build reims_vgpu_c.dll. Install via https://rustup.rs/'
}

$m2vCrateDir    = ((Join-Path $m2vDir 'crates\metal2vulkan') -replace '\\', '/')
$m2vRuntimeDir  = ((Join-Path $m2vDir 'crates\metal2vulkan-runtime') -replace '\\', '/')
$cargoPatchToml = Join-Path $BuildRoot 'svmetal-cargo-patch.toml'
$patchCfgContent = @"
[patch."https://github.com/steelbrain/metal2vulkan"]
metal2vulkan = { path = "$m2vCrateDir" }
metal2vulkan-runtime = { path = "$m2vRuntimeDir" }
"@
[System.IO.File]::WriteAllText($cargoPatchToml, $patchCfgContent, [System.Text.UTF8Encoding]::new($false))
Write-Output "Wired local pinned metal2vulkan ($m2vHead) crates into Cargo via $cargoPatchToml"

Write-Output "Building reims-vgpu-c (release, -j $Jobs)..."
# Prefer matching VS CMake discovered via vswhere or standard paths so sdl3-sys never picks a mismatched generator
$cmakeDirs = @()
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (Test-Path -LiteralPath $vswhere) {
  $inst = & $vswhere -latest -products * -property installationPath 2>$null
  if ($inst) {
    $cand = Join-Path $inst 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin'
    if (Test-Path -LiteralPath $cand) { $cmakeDirs += $cand }
  }
}
$cmakeDirs += @(
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\18\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin",
  "${env:ProgramFiles}\Microsoft Visual Studio\18\Community\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin",
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin",
  "${env:ProgramFiles}\CMake\bin"
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -Unique
if ($cmakeDirs.Count -gt 0) { $env:PATH = "$($cmakeDirs -join ';');$env:PATH" }

$rustcVer = (& rustc --version 2>$null)
$cargoVer = (& cargo --version 2>$null)

# Avoid Windows MAX_PATH (260 chars) MSBuild FileTracker error FTK1011 in sdl3-sys CMake TryCompile
# when the repository is cloned under a deep path (e.g. C:\Users\<name>\Documents\...).
$prevTargetDir = $env:CARGO_TARGET_DIR
$effectiveTargetDir = if ($env:CARGO_TARGET_DIR) {
  $env:CARGO_TARGET_DIR
} elseif ($reimsDir.Length -gt 55) {
  Join-Path ([System.IO.Path]::GetTempPath()) 'svm-t'
} else {
  Join-Path $reimsDir 'target'
}
$env:CARGO_TARGET_DIR = $effectiveTargetDir
Write-Output "Cargo target dir: $effectiveTargetDir"

Push-Location -LiteralPath $reimsDir
try {
  $prevEap = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  & cargo build --config $cargoPatchToml -j $Jobs --release -p reims-vgpu-c
  $cargoRc = $LASTEXITCODE
  $ErrorActionPreference = $prevEap
  if ($cargoRc -ne 0) { throw "cargo build -p reims-vgpu-c failed ($cargoRc)" }
} finally {
  Pop-Location
  if ($null -eq $prevTargetDir) { Remove-Item Env:CARGO_TARGET_DIR -ErrorAction SilentlyContinue } else { $env:CARGO_TARGET_DIR = $prevTargetDir }
}

$dllOut = Join-Path $effectiveTargetDir 'release\reims_vgpu_c.dll'
if (!(Test-Path -LiteralPath $dllOut)) { throw "Expected output not found: $dllOut" }
$dllSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $dllOut).Hash.ToLower()
$lockFile = Join-Path $reimsDir 'Cargo.lock'
$lockSha = if (Test-Path -LiteralPath $lockFile) { (Get-FileHash -Algorithm SHA256 -LiteralPath $lockFile).Hash.ToLower() } else { '' }
Write-Output "BUILT reims_vgpu_c.dll ($((Get-Item -LiteralPath $dllOut).Length) bytes, sha256=$dllSha)"

$qemuBin = Join-Path $coreRoot 'work\qemu\bin'
if (Test-Path -LiteralPath $qemuBin) {
  Copy-Item -LiteralPath $dllOut -Destination (Join-Path $qemuBin 'reims_vgpu_c.dll') -Force
  Write-Output "Deployed reims_vgpu_c.dll -> $qemuBin\reims_vgpu_c.dll"
}

$workDir = Join-Path $coreRoot 'work'
New-Item -ItemType Directory -Path $workDir -Force | Out-Null
$prov = [ordered]@{
  built_utc = (Get-Date).ToUniversalTime().ToString('o')
  svmetal_core_version = [string]$manifest.svmetal_core_version
  rustc_version = [string]$rustcVer
  cargo_version = [string]$cargoVer
  reims_vgpu_commit = $reimsHead
  reims_vgpu_patches = $reimsPatchRecords
  metal2vulkan_commit = $m2vHead
  metal2vulkan_wired_local = $true
  metal2vulkan_patches = $m2vPatchRecords
  cargo_lock_sha256 = $lockSha
  reims_vgpu_c_dll_bytes = (Get-Item -LiteralPath $dllOut).Length
  reims_vgpu_c_dll_sha256 = $dllSha
}
$provPath = Join-Path $workDir 'build-provenance.json'
[System.IO.File]::WriteAllText($provPath, (($prov | ConvertTo-Json -Depth 6) + "`r`n"), [System.Text.UTF8Encoding]::new($false))
Write-Output "Recorded build provenance -> $provPath"

if (-not $SkipNetProxy -and (Get-Command go.exe -ErrorAction SilentlyContinue)) {
  $npScript = Join-Path $coreRoot 'services\netproxy\Build-NetProxy.ps1'
  if (Test-Path -LiteralPath $npScript) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $npScript
    if ($LASTEXITCODE -ne 0) { throw "Build-NetProxy.ps1 failed ($LASTEXITCODE)" }
  }
}

if (-not $SkipQemuSync) {
  $qemuHead = Sync-Repo $manifest.upstream.qemu_reims_vgpu.repository $manifest.upstream.qemu_reims_vgpu.pinned_commit $qemuDir
  $qemuPatchRecords = Apply-PatchStack $qemuDir $manifest.upstream.qemu_reims_vgpu.patches
  Write-Output "QEMU source pinned & patched at $qemuDir ($qemuHead, $($qemuPatchRecords.Count) patches). Build via MSYS2 MINGW64: bash core/scripts/Build-QemuAudio.sh --reims-lib-dir <reims-release-dir>"
}
