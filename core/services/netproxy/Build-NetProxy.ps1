# SVMetal Core v0.8.4.1 — Reproducible Go Transparent Proxy Gateway Builder (svnet_tproxy.exe)
# Builds the user-space L2/L3 gVisor netstack transparent proxy gateway (TCP/UDP/DNS over local SOCKS5,
# fail-closed when proxy disconnects, host 10.0.2.2 loopback preserved) into core/work/svnet_tproxy.exe.
param(
  [string]$OutExe = '',
  [switch]$RunTests
)
$ErrorActionPreference = 'Stop'

$netProxyDir = $PSScriptRoot
$coreRoot    = Split-Path (Split-Path $netProxyDir -Parent) -Parent
$workDir     = Join-Path $coreRoot 'work'
if (-not $OutExe) { $OutExe = Join-Path $workDir 'svnet_tproxy.exe' }

if (-not (Get-Command go.exe -ErrorAction SilentlyContinue)) {
  throw 'Go 1.22+ (go.exe) is required to build svnet_tproxy.exe. Install from https://go.dev/dl/'
}

$outParent = Split-Path $OutExe -Parent
if ($outParent -and !(Test-Path -LiteralPath $outParent)) {
  New-Item -ItemType Directory -Path $outParent -Force | Out-Null
}

Push-Location -LiteralPath $netProxyDir
try {
  $goVer = (& go version).Trim()
  Write-Output "Building svnet_tproxy.exe with $goVer..."

  if ($RunTests) {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & go test -v -run '^TestTransparentProxyEndToEnd$' ./...
    $testRc = $LASTEXITCODE
    $ErrorActionPreference = $prevEap
    if ($testRc -ne 0) { throw "go test failed ($testRc)" }
  }

  $prevCgo = $env:CGO_ENABLED
  $env:CGO_ENABLED = '0'
  try {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & go build -trimpath -ldflags '-s -w' -o $OutExe .
    $buildRc = $LASTEXITCODE
    $ErrorActionPreference = $prevEap
    if ($buildRc -ne 0) { throw "go build svnet_tproxy.exe failed ($buildRc)" }
  } finally {
    if ($null -eq $prevCgo) { Remove-Item Env:CGO_ENABLED -ErrorAction SilentlyContinue } else { $env:CGO_ENABLED = $prevCgo }
  }
} finally {
  Pop-Location
}

if (!(Test-Path -LiteralPath $OutExe)) { throw "Expected binary not found: $OutExe" }
$sha  = (Get-FileHash -Algorithm SHA256 -LiteralPath $OutExe).Hash.ToLower()
$size = (Get-Item -LiteralPath $OutExe).Length
$leaf = Split-Path $OutExe -Leaf
[System.IO.File]::WriteAllText("$OutExe.sha256", "$sha  $leaf`n", [System.Text.UTF8Encoding]::new($false))
Write-Output "BUILT $OutExe ($size bytes, sha256=$sha)"
