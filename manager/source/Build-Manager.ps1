# SVMetal Manager — Reproducible Roslyn C# WPF Build Script (.NET Framework 4.8 x64)
param(
  [string]$Version = '0.2.4'
)
$ErrorActionPreference = 'Stop'

$srcRoot = $PSScriptRoot
$mgrRoot = Split-Path $srcRoot -Parent
$relDir  = Join-Path $mgrRoot "releases\v$Version"
$outExe  = Join-Path $relDir 'SVMetalManager.exe'
$icoPath = Join-Path $mgrRoot 'assets\svmetal-manager.ico'
$manPath = Join-Path $srcRoot 'app.manifest'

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
if (-not $csc) { throw 'Roslyn csc.exe not found. Install Visual Studio 2022 / Build Tools with .NET desktop build tools.' }

$fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @(
  "$fx\mscorlib.dll",
  "$fx\System.dll",
  "$fx\System.Core.dll",
  "$fx\System.Drawing.dll",
  "$fx\System.Windows.Forms.dll",
  "$fx\System.Xaml.dll",
  "$fx\System.Net.Http.dll",
  "$fx\System.Web.Extensions.dll",
  "$fx\System.IO.Compression.dll",
  "$fx\System.IO.Compression.FileSystem.dll",
  "$fx\WPF\WindowsBase.dll",
  "$fx\WPF\PresentationCore.dll",
  "$fx\WPF\PresentationFramework.dll"
)

$csFiles = @(Get-ChildItem $srcRoot -Recurse -Filter '*.cs' | Sort-Object FullName | ForEach-Object { $_.FullName })
Write-Output "Building SVMetalManager.exe with Roslyn ($($csFiles.Count) source files)..."

New-Item -ItemType Directory -Path $relDir -Force | Out-Null
$argList = @(
  '-nologo',
  '-target:winexe',
  '-platform:x64',
  '-optimize+',
  '-langversion:7.3',
  "-out:$outExe",
  "-win32icon:$icoPath",
  "-win32manifest:$manPath"
)
foreach ($r in $refs) { $argList += "-r:$r" }
$argList += $csFiles

& $csc @argList
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE" }

$sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $outExe).Hash.ToLower()
$size = (Get-Item $outExe).Length
Set-Content -Path "$relDir\SVMetalManager.exe.sha256" -Value "$sha  SVMetalManager.exe" -Encoding ASCII
Write-Output "BUILD PASS: $outExe ($size bytes, sha256=$sha)"
