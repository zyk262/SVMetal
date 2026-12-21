param([string]$Run,[long]$Since,[int]$Qemu=0)
$start=[DateTimeOffset]::FromUnixTimeSeconds($Since).LocalDateTime
$dir="$env:windir\LiveKernelReports\WATCHDOG"
$faultIds=@(4101,17,18,19,20,41,1001,14,1,46,47,129,153,6008)
try{Get-ChildItem $dir -ErrorAction Stop|Out-Null}catch{"WATCHDOG unavailable: $_"|Add-Content "$Run\events.log" -Encoding UTF8;$dir=$null}

function Get-LatestRecId([string]$Ch) {
 try {
  $ev = Get-WinEvent -LogName $Ch -MaxEvents 1 -ErrorAction Stop
  if ($null -ne $ev) { return [int64]$ev.RecordId }
 } catch {}
 return [int64]0
}

$cursors = @{
 'System' = Get-LatestRecId 'System'
 'Application' = Get-LatestRecId 'Application'
}
"SV082 incremental observer cursors: System=$($cursors['System']) Application=$($cursors['Application'])"|Add-Content "$Run\events.log" -Encoding UTF8

do{
 $hits=@()
 foreach($log in 'System','Application'){
  $prev = [int64]$cursors[$log]
  $xpath = "*[System[EventRecordID > $prev]]"
  try{
   $batch = @(Get-WinEvent -LogName $log -FilterXPath $xpath -Oldest -ErrorAction Stop)
   if($batch.Count -gt 0){
    $maxId = $prev
    foreach($e in $batch){ if([int64]$e.RecordId -gt $maxId){ $maxId = [int64]$e.RecordId } }
    $cursors[$log] = $maxId
    $hits += @($batch | Where-Object {
     ($_.Id -in $faultIds) -and (
      ($_.ProviderName -match 'nvlddmkm|WHEA|Display|amdkmdag|amdwddmg|Kernel-Power|storport|stornvme|^disk$') -or
      ($_.Id -eq 6008) -or
      ($_.Id -eq 1001 -and $_.Message -match 'LiveKernelEvent|BugCheck')
     )
    })
   }
  }catch{if($_.FullyQualifiedErrorId -notmatch 'NoMatchingEventsFound'){"$log unavailable: $_"|Add-Content "$Run\events.log" -Encoding UTF8}}
 }
 if($dir){$hits+=@(Get-ChildItem $dir -Filter *.dmp -ErrorAction Ignore|Where-Object {$_.LastWriteTime -ge $start})}
 if($hits.Count){
  $summary = if($hits[0].PSObject.Properties['Id']){"Event $($hits[0].LogName) $($hits[0].Id) ($($hits[0].ProviderName))"}else{"WATCHDOG dump $($hits[0].Name)"}
  $summary|Set-Content "$Run\ALERT" -Encoding UTF8
  $hits|Format-List TimeCreated,RecordId,LogName,ProviderName,Id,Message,FullName,LastWriteTime|Out-File "$Run\events.log" -Append -Encoding UTF8
  break
 }
 if(!$Qemu){break}
 $proc=Get-Process -Id $Qemu -ErrorAction Ignore
 if($proc){
  try{
   $gpu=Get-CimInstance Win32_PerfRawData_GPUPerformanceCounters_GPUEngine -Filter "Name LIKE 'pid_$($Qemu)[_]%'" -OperationTimeoutSec 4 -ErrorAction Stop
   if($gpu){$gpu|Select-Object @{n='Time';e={Get-Date -Format o}},Name,RunningTime,Timestamp_Sys100NS|Export-Csv "$Run\gpu.csv" -Append -NoTypeInformation -Encoding utf8}
  }catch{"GPU counter unavailable $_"|Add-Content "$Run\events.log" -Encoding UTF8}
  $row=[pscustomobject]@{Time=(Get-Date -Format o);Pid=$Qemu;CpuSeconds=$proc.CPU;WorkingSet=$proc.WorkingSet64;PrivateBytes=$proc.PrivateMemorySize64;Threads=$proc.Threads.Count}
  $row|Export-Csv "$Run\process.csv" -Append -NoTypeInformation -Encoding utf8
 }
 Start-Sleep -Seconds 2
}while(Get-Process -Id $Qemu -ErrorAction Ignore)
"checked through $(Get-Date -Format o) cursors(System=$($cursors['System']),Application=$($cursors['Application']))"|Add-Content "$Run\events.log" -Encoding UTF8
