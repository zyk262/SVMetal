param([int]$Parent)
$ErrorActionPreference='Stop'
$x = Join-Path (Split-Path $PSScriptRoot -Parent) 'work'
if (!(Test-Path -LiteralPath $x)) { New-Item -ItemType Directory -Path $x -Force | Out-Null }
$dir = Join-Path $env:SystemRoot 'LiveKernelReports\WATCHDOG'
. (Join-Path $PSScriptRoot 'Ti.ps1')
$begin = Get-Date
$log = Join-Path $x ("guard-{0}.txt" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
$monoWatch = [System.Diagnostics.Stopwatch]::StartNew()
$maxDurationSec = 24 * 3600
$faultIds = @(4101,17,18,19,20,41,1001,14,1,46,47,129,153,6008)
$watchSession = [Guid]::NewGuid().ToString('N').Substring(0, 12)
$watchStartTicks = [int64]0
try {
 $watchStartTicks = (Get-Process -Id $PID).StartTime.ToFileTimeUtc()
} catch {
 $watchStartTicks = [DateTime]::UtcNow.ToFileTimeUtc()
}

function Write-GuardAlive([string]$Path, [int]$ProcId, [string]$LogPath, [int64]$StartTicks = 0, [string]$SessionId = '') {
 $content = "$ProcId`r`n"
 if ($StartTicks -gt 0) { $content += "start_ticks=$StartTicks`r`n" }
 if ($SessionId) { $content += "session=$SessionId`r`n" }
 $bytes = [System.Text.Encoding]::ASCII.GetBytes($content)
 for ($attempt = 1; $attempt -le 8; $attempt++) {
  try {
   $fs = [System.IO.FileStream]::new(
    $Path,
    [System.IO.FileMode]::OpenOrCreate,
    [System.IO.FileAccess]::Write,
    [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete
   )
   try {
    $fs.Position = 0
    $fs.Write($bytes, 0, $bytes.Length)
    $fs.SetLength($bytes.Length)
    $fs.Flush()
   } finally {
    $fs.Dispose()
   }
   return $true
  } catch [System.IO.IOException] {
   if ($attempt -eq 8) {
    "WARN $(Get-Date -Format o) Write-GuardAlive contention after 8 retries: $($_.Exception.Message)" | Out-File $LogPath -Append -ErrorAction SilentlyContinue
    return $false
   }
   Start-Sleep -Milliseconds 25
  }
 }
 return $false
}

function Show-PowerWarningPopup([string]$Msg, [string]$LogPath) {
 try {
  $safeMsg = $Msg.Replace("'", "''")
  $code = "Add-Type -AssemblyName System.Windows.Forms; [void][System.Windows.Forms.MessageBox]::Show('$safeMsg', 'SVMetal GPU Power Warning', [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Warning, [System.Windows.Forms.MessageBoxDefaultButton]::Button1, [System.Windows.Forms.MessageBoxOptions]::DefaultDesktopOnly)"
  $enc = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($code))
  $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
  Start-Process -FilePath $ps -ArgumentList @('-NoProfile','-WindowStyle','Hidden','-EncodedCommand',$enc) -WindowStyle Hidden | Out-Null
 } catch {
  "WARN $(Get-Date -Format o) Show-PowerWarningPopup failed: $($_.Exception.Message)" | Out-File $LogPath -Append -ErrorAction SilentlyContinue
 }
}

function Write-GuardCsv([string]$CsvPath, $Sample, [string]$LogPath) {
 for ($attempt = 1; $attempt -le 5; $attempt++) {
  try {
   $Sample | Export-Csv $CsvPath -Append -NoTypeInformation
   return $true
  } catch [System.IO.IOException] {
   if ($attempt -eq 5) {
    "WARN $(Get-Date -Format o) Write-GuardCsv contention after 5 retries: $($_.Exception.Message)" | Out-File $LogPath -Append -ErrorAction SilentlyContinue
    return $false
   }
   Start-Sleep -Milliseconds 20
  }
 }
 return $false
}

function Get-LatestEventRecordId([string]$Channel) {
 try {
  $ev = Get-WinEvent -LogName $Channel -MaxEvents 1 -ErrorAction Stop
  if ($null -ne $ev) { return [int64]$ev.RecordId }
 } catch {}
 return [int64]0
}

function Read-IncrementalEvents([string]$Channel, [ref]$CursorRef) {
 $prev = [int64]$CursorRef.Value
 $xpath = "*[System[EventRecordID > $prev]]"
 try {
  $batch = @(Get-WinEvent -LogName $Channel -FilterXPath $xpath -Oldest -ErrorAction Stop)
  if ($batch.Count -gt 0) {
   $maxRec = $prev
   foreach ($e in $batch) {
    if ([int64]$e.RecordId -gt $maxRec) { $maxRec = [int64]$e.RecordId }
   }
   $CursorRef.Value = $maxRec
  }
  return $batch
 } catch {
  if ($_.FullyQualifiedErrorId -match 'NoMatchingEventsFound') { return @() }
  throw
 }
}

try{
 if(-not [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'WATCHDOG needs a separate admin console.'}
 if(Test-Path -LiteralPath (Join-Path $x 'STOP.txt')){throw 'STOP already latched'}
 $base = if (Test-Path -LiteralPath $dir) { @(Get-ChildItem -LiteralPath $dir -Filter *.dmp -ErrorAction SilentlyContinue) } else { @() }
 $base|Select-Object Name,Length,LastWriteTime|Out-File $log
 $seen=@{};foreach($f in $base){$seen[$f.Name]=$f.LastWriteTimeUtc.Ticks}

 # Initialize strictly monotonic EventRecordID cursors per channel (immune to wall-clock adjustments, O(delta) cost)
 $sysCursor = Get-LatestEventRecordId 'System'
 $appCursor = Get-LatestEventRecordId 'Application'
 "SV0841 incremental event cursors: System=$sysCursor Application=$appCursor session=$watchSession start_ticks=$watchStartTicks"|Out-File $log -Append
 $nextScanMono = 0.0
 $nextPowerPopupMono = 0.0
 "Monitoring from $begin (SV0841 incremental cursor mode, PID=$PID, session=$watchSession, 24h cap, power-warn=popup-only). Ctrl+C after VM exit."

 while($monoWatch.Elapsed.TotalSeconds -lt $maxDurationSec){
  if($Parent -and !(Get-Process -Id $Parent -ErrorAction Ignore)){break}
  if (Test-Path -LiteralPath $dir) {
   foreach($f in Get-ChildItem -LiteralPath $dir -Filter *.dmp -ErrorAction SilentlyContinue){
    if(!$seen.ContainsKey($f.Name) -or $seen[$f.Name] -ne $f.LastWriteTimeUtc.Ticks){
     "WATCHDOG $($f.Name) $($f.LastWriteTime)"|Tee-Object -FilePath (Join-Path $x 'STOP.txt')|Out-File $log -Append
     return
    }
   }
  }
  if(Test-Path -LiteralPath (Join-Path $x 'STOP.txt')){break}

  # Refresh heartbeat before event/GPU poll so wake bursts stay well inside 15s monotonic tolerance
  [void](Write-GuardAlive (Join-Path $x 'guard.alive') $PID $log $watchStartTicks $watchSession)

  $nowMono = $monoWatch.Elapsed.TotalSeconds
  if($nowMono -ge $nextScanMono){
   $sysBatch = @(Read-IncrementalEvents 'System' ([ref]$sysCursor))
   if($sysBatch.Count -gt 0){
    $critical = @($sysBatch | Where-Object { $_.ProviderName -in @('nvlddmkm','Microsoft-Windows-WHEA-Logger') })
    if($critical.Count -gt 0){
     "Driver or WHEA event see $log"|Set-Content (Join-Path $x 'STOP.txt')
     $critical|Format-List TimeCreated,RecordId,ProviderName,Id,Message|Out-File $log -Append
     return
    }
    $sysFaults = @($sysBatch | Where-Object {
     ($_.Id -in $faultIds) -and (
      ($_.ProviderName -match 'nvlddmkm|WHEA|Display|amdkmdag|amdwddmg|Kernel-Power|storport|stornvme|^disk$') -or
      ($_.Id -eq 6008) -or
      ($_.Id -eq 1001 -and $_.Message -match 'LiveKernelEvent|BugCheck')
     )
    })
    if($sysFaults.Count -gt 0){
     "Event System $($sysFaults[0].Id) see $log"|Set-Content (Join-Path $x 'STOP.txt')
     $sysFaults|Format-List TimeCreated,RecordId,ProviderName,Id,Message|Out-File $log -Append
     return
    }
   }

   $appBatch = @(Read-IncrementalEvents 'Application' ([ref]$appCursor))
   if($appBatch.Count -gt 0){
    $appFaults = @($appBatch | Where-Object {
     ($_.Id -in $faultIds) -and (
      ($_.ProviderName -match 'nvlddmkm|WHEA|Display|amdkmdag|amdwddmg|Kernel-Power|storport|stornvme|^disk$') -or
      ($_.Id -eq 6008) -or
      ($_.Id -eq 1001 -and $_.Message -match 'LiveKernelEvent|BugCheck')
     )
    })
    if($appFaults.Count -gt 0){
     "Event Application $($appFaults[0].Id) see $log"|Set-Content (Join-Path $x 'STOP.txt')
     $appFaults|Format-List TimeCreated,RecordId,ProviderName,Id,Message|Out-File $log -Append
     return
    }
   }
   $nextScanMono = $monoWatch.Elapsed.TotalSeconds + 2.0
  }

  try{
   $sample=Read-TiSample
   [void](Write-GuardCsv "$log.csv" $sample $log)
   Test-TiLimits $sample
   $pwrWarn = Test-TiPowerWarning $sample
   if($pwrWarn){
    "POWER_WARN $(Get-Date -Format o) avg=$($sample.average_power_draw)W inst=$($sample.instant_power_draw)W temp=$($sample.gpu_temp)C util=$($sample.gpu_util)%"|Out-File $log -Append -ErrorAction SilentlyContinue
    if($monoWatch.Elapsed.TotalSeconds -ge $nextPowerPopupMono){
     $nextPowerPopupMono = $monoWatch.Elapsed.TotalSeconds + 300.0
     Show-PowerWarningPopup -Msg $pwrWarn -LogPath $log
    }
   }
  }catch{"NV STOP $_"|Set-Content (Join-Path $x 'STOP.txt');throw}

  [void](Write-GuardAlive (Join-Path $x 'guard.alive') $PID $log $watchStartTicks $watchSession)
  Start-Sleep -Milliseconds 750
 }
}catch{
 "WATCH_EXCEPTION $(Get-Date -Format o) $($_.Exception.GetType().FullName): $($_.Exception.Message)"|Out-File $log -Append -ErrorAction SilentlyContinue
 throw
}finally{"guard ended $(Get-Date -Format o) cursors(System=$sysCursor,Application=$appCursor)"|Out-File $log -Append -ErrorAction SilentlyContinue}
