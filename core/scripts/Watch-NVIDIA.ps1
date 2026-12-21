param([int]$Parent)
$ErrorActionPreference='Stop'
$x=Join-Path (Split-Path $PSScriptRoot -Parent) 'work'
$dir="$env:windir\LiveKernelReports\WATCHDOG"
. "$PSScriptRoot\Ti.ps1"
$begin=Get-Date
$log="$x\guard-$(Get-Date -Format yyyyMMdd-HHmmss).txt"
$monoWatch=[System.Diagnostics.Stopwatch]::StartNew()
$maxDurationSec=24*3600
$faultIds=@(4101,17,18,19,20,41,1001,14,1,46,47,129,153,6008)

function Write-GuardAlive([string]$Path, [int]$ProcId, [string]$LogPath) {
 $bytes = [System.Text.Encoding]::ASCII.GetBytes("$ProcId`r`n")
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
 if(Test-Path "$x\STOP.txt"){throw 'STOP already latched'}
 $base=@(Get-ChildItem -LiteralPath $dir -Filter *.dmp)
 $base|Select-Object Name,Length,LastWriteTime|Out-File $log
 $seen=@{};foreach($f in $base){$seen[$f.Name]=$f.LastWriteTimeUtc.Ticks}

 # Initialize strictly monotonic EventRecordID cursors per channel (immune to wall-clock adjustments, O(delta) cost)
 $sysCursor = Get-LatestEventRecordId 'System'
 $appCursor = Get-LatestEventRecordId 'Application'
 "SV082 incremental event cursors: System=$sysCursor Application=$appCursor"|Out-File $log -Append
 $nextScanMono = 0.0
 "Monitoring from $begin (SV082 incremental cursor mode, 24h cap). Ctrl+C after VM exit."

 while($monoWatch.Elapsed.TotalSeconds -lt $maxDurationSec){
  if($Parent -and !(Get-Process -Id $Parent -ErrorAction Ignore)){break}
  foreach($f in Get-ChildItem -LiteralPath $dir -Filter *.dmp){
   if(!$seen.ContainsKey($f.Name) -or $seen[$f.Name] -ne $f.LastWriteTimeUtc.Ticks){
    "WATCHDOG $($f.Name) $($f.LastWriteTime)"|Tee-Object -FilePath "$x\STOP.txt"|Out-File $log -Append
    return
   }
  }
  if(Test-Path "$x\STOP.txt"){break}

  # Refresh heartbeat before event/GPU poll so wake bursts stay well inside 15s monotonic tolerance
  [void](Write-GuardAlive "$x\guard.alive" $PID $log)

  $nowMono = $monoWatch.Elapsed.TotalSeconds
  if($nowMono -ge $nextScanMono){
   $sysBatch = @(Read-IncrementalEvents 'System' ([ref]$sysCursor))
   if($sysBatch.Count -gt 0){
    $critical = @($sysBatch | Where-Object { $_.ProviderName -in @('nvlddmkm','Microsoft-Windows-WHEA-Logger') })
    if($critical.Count -gt 0){
     "Driver or WHEA event see $log"|Set-Content "$x\STOP.txt"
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
     "Event System $($sysFaults[0].Id) see $log"|Set-Content "$x\STOP.txt"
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
     "Event Application $($appFaults[0].Id) see $log"|Set-Content "$x\STOP.txt"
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
  }catch{"NV STOP $_"|Set-Content "$x\STOP.txt";throw}

  [void](Write-GuardAlive "$x\guard.alive" $PID $log)
  Start-Sleep -Milliseconds 750
 }
}catch{
 "WATCH_EXCEPTION $(Get-Date -Format o) $($_.Exception.GetType().FullName): $($_.Exception.Message)"|Out-File $log -Append -ErrorAction SilentlyContinue
 throw
}finally{"guard ended $(Get-Date -Format o) cursors(System=$sysCursor,Application=$appCursor)"|Out-File $log -Append -ErrorAction SilentlyContinue}
