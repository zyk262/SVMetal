# SVMetal v0.7.9 — Read-Only Host USB Device Inspector & Safety Guard
# NEVER opens, claims, resets, or changes drivers on any host USB device.
$ErrorActionPreference = 'Continue'

Write-Output "=== SVMetal v0.7.9 Host USB Read-Only Inspection ($(Get-Date -Format o)) ==="

$forbiddenPattern = 'ROOT_HUB|ROOT_DEVICE_ROUTER|USB4|Thunderbolt|Keyboard|Mouse|HID|Mass Storage|Disk|UAS|NVMe|Bluetooth|Camera|Hub|GPU|NVIDIA|Radeon|ASMedia'
$devs = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match '^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}' })

$rows = foreach ($d in $devs) {
  $m = [regex]::Match($d.InstanceId, 'VID_([0-9A-F]{4})&PID_([0-9A-F]{4})')
  $vidpid = "$($m.Groups[1].Value.ToLower()):$($m.Groups[2].Value.ToLower())"
  $cls = [string]$d.Class
  $name = [string]$d.FriendlyName
  $isForbidden = ($cls -in 'Keyboard','Mouse','HIDClass','DiskDrive','USB','Bluetooth','Camera','Image','Net','Display') -or ($name -match $forbiddenPattern)
  $isAudioMidi = ($cls -in 'MEDIA','AudioEndpoint') -or ($name -match 'Audio|MIDI|Synth|Piano|DAC|Focusrite|Steinberg|MOTU|RME|PreSonus|Arturia|Akai|Novation|Roland|Yamaha|Korg|Scarlett|UMC')
  $policy = if ($isAudioMidi -and -not ($name -match $forbiddenPattern)) { 'CANDIDATE (Audio/MIDI)' } elseif ($isForbidden) { 'FORBIDDEN (Host Critical)' } else { 'REVIEW_REQUIRED' }
  [pscustomobject]@{
    VidPid = $vidpid
    Class  = $cls
    Policy = $policy
    Name   = $name
  }
}

$rows | Sort-Object VidPid -Unique | Format-Table -AutoSize
Write-Output "Total unique USB VID:PID entries observed: $(@($rows | Sort-Object VidPid -Unique).Count)"
Write-Output ""
Write-Output "SAFETY POLICY:"
Write-Output "  1. SVMetal NEVER touches host keyboards, mice, hubs, USB4/TB4 routers, GPUs, or storage disks."
Write-Output "  2. Physical QEMU usb-host passthrough on Windows requires WinUSB (or UsbDk) binding on the target VID:PID."
Write-Output "     SVMetal NEVER installs WinUSB/UsbDk automatically (user manual confirmation required)."
Write-Output "  3. For USB MIDI keyboards WITHOUT changing Windows drivers, use SVMetal's built-in RTP-MIDI bridge (midi=on)."
