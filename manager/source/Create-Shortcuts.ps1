# SVMetal Manager — Create or Upgrade Windows Desktop Shortcuts (Preserves older release binaries for rollback)
param(
  [string]$Version = '0.2.4'
)
$ErrorActionPreference = 'Stop'

$mgrRoot = Split-Path $PSScriptRoot -Parent
$exePath = Join-Path $mgrRoot "releases\v$Version\SVMetalManager.exe"
$icoMain = Join-Path $mgrRoot 'assets\svmetal-manager.ico'
$icoQuick = Join-Path $mgrRoot 'assets\svmetal-quickstart.ico'
$desktop = [Environment]::GetFolderPath('Desktop')

if (!(Test-Path $exePath)) { throw "Missing release binary: $exePath" }

$ws = New-Object -ComObject WScript.Shell

# 1. SVMetal Manager
$lnk1Path = Join-Path $desktop 'SVMetal Manager.lnk'
$s1 = $ws.CreateShortcut($lnk1Path)
$s1.TargetPath = $exePath
$s1.WorkingDirectory = Split-Path $exePath -Parent
$s1.IconLocation = "$icoMain,0"
$s1.Description = "SVMetal Manager v$Version — macOS 虚拟机图形化管理系统"
$s1.Save()

# 2. SVMetal 快速启动 (executes full security preflight via --quick-start, never bypasses safety checks)
$lnk2Path = Join-Path $desktop 'SVMetal 快速启动.lnk'
$s2 = $ws.CreateShortcut($lnk2Path)
$s2.TargetPath = $exePath
$s2.Arguments = '--quick-start'
$s2.WorkingDirectory = Split-Path $exePath -Parent
$s2.IconLocation = "$icoQuick,0"
$s2.Description = "SVMetal v$Version 快速启动（含完整 GPU UUID 与安全预检）"
$s2.Save()

Write-Output "Updated shortcuts to SVMetal Manager v$Version (older binaries in releases\v0.1.0 and v0.1.1 preserved for rollback):"
Get-Item $lnk1Path, $lnk2Path | Select-Object FullName, Length, LastWriteTime | Format-Table -AutoSize
