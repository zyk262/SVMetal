param([string]$Run)
$ErrorActionPreference = 'Stop'
$coreRoot = Split-Path $PSScriptRoot -Parent
$root = Join-Path $coreRoot 'work'
if (!$Run) {
  $latest = Get-ChildItem -LiteralPath (Join-Path $root 'runs') -Directory -Filter '*-Guest' -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1
  if ($latest) { $Run = $latest.FullName }
}
if (!$Run -or !(Test-Path -LiteralPath $Run)) { throw "No guest run found under $(Join-Path $root 'runs')" }

$epoch = [long](Get-Content -LiteralPath (Join-Path $Run 'epoch.txt'))
& (Join-Path $PSScriptRoot 'events.ps1') -Run $Run -Since $epoch
if (Test-Path -LiteralPath (Join-Path $Run 'ALERT')) {
  "Alert in $Run" | Set-Content -LiteralPath (Join-Path $root 'STOP.txt') -Encoding UTF8
}
$log = Join-Path $Run 'qemu.log'
if (Test-Path -LiteralPath $log) {
  Select-String -Path $log -Pattern 'SV073|SV075|SV076|SV080|SV082|hardware video:|VA-API|Vulkan device|over-texture:|Device[_ ]Lost|timeout|failure|was lost at' |
    ForEach-Object { "$($_.LineNumber) $($_.Line)" } |
    Set-Content -LiteralPath (Join-Path $Run 'highlights.txt') -Encoding UTF8
  Get-Content -LiteralPath (Join-Path $Run 'highlights.txt') -Tail 8
}

# Copy text logs into a staging folder and scrub any legacy OSK/token strings before zipping
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ("svmetal-collect-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
try {
  $files = @(Get-ChildItem -LiteralPath $Run -File | Where-Object { $_.Extension -in '.txt','.csv','.json','.log' -or $_.Name -eq 'ALERT' })
  $start = [DateTimeOffset]::FromUnixTimeSeconds($epoch).LocalDateTime
  $evidence = @(Get-ChildItem -LiteralPath $root -Filter 'guard-*.txt*' -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $start.AddSeconds(-3) })
  $stopF = Join-Path $root 'STOP.txt'
  if (Test-Path -LiteralPath $stopF) { $evidence += Get-Item -LiteralPath $stopF }
  $permF = Join-Path $PSScriptRoot 'permission-Guest.log'
  if (Test-Path -LiteralPath $permF) { $evidence += Get-Item -LiteralPath $permF }
  foreach ($f in (@($files) + $evidence)) {
    $raw = Get-Content -Raw -Encoding UTF8 -LiteralPath $f.FullName -ErrorAction SilentlyContinue
    if ($null -eq $raw) { continue }
    $scrubbed = $raw -replace '(?i)(osk=)[^,"\r\n]+?(?=(?:,|"|\s+-[a-z]|$))', '$1<REDACTED>' `
                     -replace '(?i)(Bearer\s+)[A-Za-z0-9_\-\.=]{8,}', '$1<REDACTED>' `
                     -replace '(?i)(X-SVMetal-Token[:=]\s*)\S+', '$1<REDACTED>'
    [System.IO.File]::WriteAllText((Join-Path $stage $f.Name), $scrubbed, [System.Text.UTF8Encoding]::new($false))
  }
  $zip = "$Run-$(Get-Date -Format yyyyMMdd-HHmmss).zip"
  Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
  Write-Output $zip
} finally {
  Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}
