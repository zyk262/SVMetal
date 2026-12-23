# SVMetal Core v0.8.4.1 + Manager v0.2.6 — Reproducible Read-Only macOS Companion Tools ISO Builder
# Builds svmetal-tools-v0841.iso (+ SHA-256) from core/tools-iso/payload/ and manager/guest-agent/ on any Windows 10/11 host.
param(
  [string]$OutIso = ''
)
$ErrorActionPreference = 'Stop'

$coreRoot = Split-Path $PSScriptRoot -Parent
$repoRoot = Split-Path $coreRoot -Parent
$mgrAgent = Join-Path $repoRoot 'manager\guest-agent'
$payload  = Join-Path $PSScriptRoot 'payload'
$isoRoot  = Join-Path $PSScriptRoot '.iso-stage'
if (-not $OutIso) { $OutIso = Join-Path $PSScriptRoot 'svmetal-tools-v0841.iso' }

if (Test-Path $isoRoot) { Remove-Item -LiteralPath $isoRoot -Recurse -Force }
Copy-Item $payload $isoRoot -Recurse -Force

function Copy-LF($src, $dst) {
  $raw = [System.IO.File]::ReadAllText($src, [System.Text.UTF8Encoding]::new($false))
  $lf  = $raw.Replace("`r`n", "`n").Replace("`r", "`n")
  [System.IO.File]::WriteAllText($dst, $lf, [System.Text.UTF8Encoding]::new($false))
}

# Sync latest unified guest agent from manager/guest-agent/
New-Item -ItemType Directory -Path "$isoRoot\guest-agent" -Force | Out-Null
Copy-LF "$mgrAgent\svguest-agent.pl"     "$isoRoot\guest-agent\svguest-agent.pl"
Copy-LF "$mgrAgent\install-svguest.sh"   "$isoRoot\guest-agent\install-svguest.sh"
Copy-LF "$mgrAgent\uninstall-svguest.sh" "$isoRoot\guest-agent\uninstall-svguest.sh"

# Normalize LF across all text payload files & regenerate SHA256SUMS.txt
Get-ChildItem $isoRoot -Recurse -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | ForEach-Object {
  Copy-LF $_.FullName $_.FullName
}
$sumLines = New-Object System.Collections.Generic.List[string]
Get-ChildItem $isoRoot -Recurse -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object FullName | ForEach-Object {
  $rel = $_.FullName.Substring($isoRoot.Length + 1).Replace('\', '/')
  $h   = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash.ToLower()
  $sumLines.Add("$h  $rel")
}
[System.IO.File]::WriteAllText("$isoRoot\SHA256SUMS.txt", (($sumLines -join "`n") + "`n"), [System.Text.UTF8Encoding]::new($false))

if (Test-Path $OutIso) { Remove-Item -LiteralPath $OutIso -Force }
$fsi = New-Object -ComObject IMAPI2FS.MsftFileSystemImage
$fsi.FileSystemsToCreate = 3
$fsi.VolumeName = 'SVMETAL_TOOLS'
$fsi.Root.AddTree($isoRoot, $false)
$result = $fsi.CreateResultImage()
$stream = $result.ImageStream

if (-not ('SVIsoStreamWriter' -as [type])) {
  Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public static class SVIsoStreamWriter {
  public static long WriteToFile(object comStream, string path) {
    IStream st = (IStream)comStream;
    byte[] buf = new byte[65536];
    IntPtr readPtr = Marshal.AllocCoTaskMem(sizeof(int));
    long total = 0;
    try {
      using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None)) {
        while (true) {
          st.Read(buf, buf.Length, readPtr);
          int n = Marshal.ReadInt32(readPtr);
          if (n <= 0) break;
          fs.Write(buf, 0, n);
          total += n;
        }
      }
      return total;
    } finally {
      Marshal.FreeCoTaskMem(readPtr);
    }
  }
}
'@
}

$bytes = [SVIsoStreamWriter]::WriteToFile($stream, $OutIso)
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($stream)
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($result)
[void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($fsi)
Remove-Item -LiteralPath $isoRoot -Recurse -Force

$isoName = Split-Path $OutIso -Leaf
$isoSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $OutIso).Hash.ToLower()
Write-Output "Built ISO: $OutIso ($bytes bytes, sha256=$isoSha)"
Set-Content -Path "$OutIso.sha256" -Value "$isoSha  $isoName" -Encoding ASCII
