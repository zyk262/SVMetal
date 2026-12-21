param([string]$Run)
$ErrorActionPreference='Stop'
$root=Join-Path (Split-Path (Split-Path (Split-Path $PSScriptRoot))) 'work\sv076\ti'
if(!$Run){$Run=(Get-ChildItem "$root\runs" -Directory -Filter '*-Guest'|Sort-Object Name -Descending|Select-Object -First 1).FullName}
if(!$Run){throw 'No guest run'}
$epoch=[long](Get-Content "$Run\epoch.txt")
& "$PSScriptRoot\events.ps1" -Run $Run -Since $epoch
if(Test-Path "$Run\ALERT"){"Alert in $Run"|Set-Content "$root\STOP.txt"}
$log=Join-Path $Run qemu.log
Select-String -Path $log -Pattern 'SV073|SV075|SV076|hardware video:|VA-API|Vulkan device|over-texture:|Device[_ ]Lost|timeout|failure|was lost at'|ForEach-Object {"$($_.LineNumber) $($_.Line)"}|Set-Content "$Run\highlights.txt" -Encoding UTF8
Get-Content "$Run\highlights.txt" -Tail 8
$files=Get-ChildItem $Run -File|Where-Object {$_.Extension -in '.txt','.csv','.json','.log' -or $_.Name -eq 'ALERT'}
$start=[DateTimeOffset]::FromUnixTimeSeconds($epoch).LocalDateTime
$evidence=@(Get-ChildItem "$root\guard-*.txt*" -File|Where-Object {$_.LastWriteTime -ge $start.AddSeconds(-3)})
if(Test-Path "$root\STOP.txt"){$evidence+=Get-Item "$root\STOP.txt"}
if(Test-Path "$PSScriptRoot\permission-Guest.log"){$evidence+=Get-Item "$PSScriptRoot\permission-Guest.log"}
$files=@($files)+$evidence
$zip="$Run-$(Get-Date -Format yyyyMMdd-HHmmss).zip"
Compress-Archive -LiteralPath $files.FullName -DestinationPath $zip
Write-Output $zip

