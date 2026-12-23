param(
  [ValidateSet('1280x720','1920x1080','2560x1440','2560x1600','')][string]$Resolution = '',
  [ValidateSet('1','2','')][string]$Scale = '',
  [ValidateSet(0,60,120)][int]$RefreshHz = 0,
  [ValidateSet('windowed','fullscreen','')][string]$WindowMode = '',
  [ValidateSet('safe-720p60','std-1080p60','hd-1440p60','hr-1440p120','native-1600p60','native-1600p120','')][string]$DisplayPreset = '',
  [string]$DiskPath = '',
  [ValidateSet('on','off','')][string]$Clipboard = '',
  [ValidateSet('on','off','')][string]$Network = '',
  [ValidateSet('on','off','')][string]$GlobalProxy = '',
  [string]$GlobalProxyAddr = '',
  [ValidateSet('virtio-net-pci','vmxnet3','e1000-82545em','')][string]$NicModel = '',
  [ValidateSet('on','off','')][string]$ToolsIso = '',
  [ValidateSet('on','off','')][string]$Audio = '',
  [ValidateSet('dsound','wav','none','')][string]$AudioBackend = '',
  [ValidateSet('virtio-sound','usb-audio','hda','hybrid','')][string]$AudioDevice = '',
  [ValidateSet('low-latency','balanced','stable','studio','')][string]$AudioProfile = '',
  [ValidateSet('auto','f32','s16','')][string]$AudioFormat = '',
  [ValidateSet('','auto','44100','48000')][string]$AudioRate = '',
  [ValidateSet('on','off','')][string]$AudioAutoRate = '',
  [ValidateSet(0,64,128,256,512)][int]$AudioBuffer = 0,
  [ValidateSet('normal','above_normal','')][string]$QemuPriority = '',
  [ValidateSet('on','off','')][string]$AudioInput = '',
  [ValidateSet('on','off','')][string]$AudioDiagTrace = '',
  [ValidateSet('on','off','')][string]$Midi = '',
  [int]$MidiPort = -1,
  [ValidateSet('on','off','')][string]$FileShare = '',
  [int]$FileSharePort = -1,
  [ValidateSet('on','off','')][string]$DragDrop = '',
  [ValidateSet('desktop','downloads','dedicated','')][string]$DropTarget = '',
  [int]$DropPort = -1,
  [ValidateSet('on','off','')][string]$DropUi = '',
  [ValidateSet('on','off','')][string]$GuestAgent = '',
  [int]$GuestHubPort = -1,
  [ValidateSet('on','off','')][string]$UsbPassthrough = '',
  [string]$UsbWhitelist = '',
  [int]$DebounceMs = -1,
  [switch]$Reset720p,
  [switch]$Show
)
$ErrorActionPreference = 'Stop'
$profilePath = Join-Path $PSScriptRoot 'profile.json'

$staticForbiddenUsb = @('0bda:9210','0e8d:7925','32c2:0018')
$forbiddenPattern   = 'ROOT_HUB|ROOT_DEVICE_ROUTER|USB4|Thunderbolt|Keyboard|Mouse|HID|Mass Storage|Disk|UAS|NVMe|Bluetooth|Camera|Hub|GPU|NVIDIA|Radeon|ASMedia'

function Test-UsbWhitelistSafe {
  param([string[]]$Entries)
  $pnp = @(Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -match '^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}' })
  foreach ($entry in $Entries) {
    $vp = $entry.Trim().ToLower()
    if ($vp -notmatch '^[0-9a-f]{4}:[0-9a-f]{4}$') {
      throw "Invalid USB whitelist entry '$entry' (expected vid:pid hex, e.g. 1235:8210)"
    }
    if ($vp -in $staticForbiddenUsb) {
      throw "USB safety guard REJECTED host-critical device '$vp'"
    }
    $parts = $vp -split ':'
    $pat = "VID_$($parts[0].ToUpper())&PID_$($parts[1].ToUpper())"
    foreach ($d in $pnp) {
      if ($d.InstanceId -like "*$pat*") {
        $cls = [string]$d.Class
        $name = [string]$d.FriendlyName
        $isForbidden = ($cls -in 'Keyboard','Mouse','HIDClass','DiskDrive','USB','Bluetooth','Camera','Image','Net','Display') -or ($name -match $forbiddenPattern)
        if ($isForbidden) {
          throw "USB safety guard REJECTED present host-critical device '$vp' (Class=$cls Name='$name')"
        }
      }
    }
  }
}

$defaultCfg = [ordered]@{
  guest_mode                = '1920x1080'
  guest_scale               = 1
  refresh_hz                = 60
  window_mode               = 'windowed'
  display_preset            = 'std-1080p60'
  disk_path                 = ''
  clipboard                 = $true
  network                   = $true
  global_proxy              = $false
  global_proxy_addr         = ''
  nic_model                 = 'virtio-net-pci'
  mac                       = '52:54:00:aa:bb:cc'
  tools_iso                 = $true
  audio                     = $true
  audio_backend             = 'dsound'
  audio_device              = 'virtio-sound'
  audio_profile             = 'studio'
  audio_format              = 'auto'
  audio_sample_rate         = 48000
  audio_auto_sample_rate    = $true
  audio_buffer_samples      = 512
  audio_input               = $false
  audio_diag_trace          = $true
  qemu_priority             = 'above_normal'
  midi                      = $false
  midi_port                 = 5004
  file_share                = $false
  file_share_port           = 18080
  drag_drop                 = $true
  drop_target               = 'desktop'
  drop_port                 = 18090
  drop_ui                   = $true
  guest_agent               = $true
  guest_hub_port            = 18095
  usb_passthrough           = $false
  usb_whitelist             = @()
  resize_debounce_ms        = 40
  host_swapchain_max_width  = 4096
  host_swapchain_max_height = 2560
}

$safe720pCfg = [ordered]@{
  guest_mode                = '1280x720'
  guest_scale               = 1
  refresh_hz                = 60
  window_mode               = 'windowed'
  display_preset            = 'safe-720p60'
  disk_path                 = ''
  clipboard                 = $false
  network                   = $false
  global_proxy              = $false
  global_proxy_addr         = ''
  nic_model                 = 'virtio-net-pci'
  mac                       = '52:54:00:aa:bb:cc'
  tools_iso                 = $false
  audio                     = $false
  audio_backend             = 'dsound'
  audio_device              = 'virtio-sound'
  audio_profile             = 'balanced'
  audio_format              = 's16'
  audio_sample_rate         = 48000
  audio_auto_sample_rate    = $false
  audio_buffer_samples      = 256
  audio_input               = $false
  audio_diag_trace          = $true
  qemu_priority             = 'normal'
  midi                      = $false
  midi_port                 = 5004
  file_share                = $false
  file_share_port           = 18080
  drag_drop                 = $false
  drop_target               = 'desktop'
  drop_port                 = 18090
  drop_ui                   = $true
  guest_agent               = $false
  guest_hub_port            = 18095
  usb_passthrough           = $false
  usb_whitelist             = @()
  resize_debounce_ms        = 40
  host_swapchain_max_width  = 4096
  host_swapchain_max_height = 2560
}

if (Test-Path $profilePath) {
  $raw = Get-Content -Raw -Encoding UTF8 $profilePath | ConvertFrom-Json
  $cfg = [ordered]@{}
  foreach ($k in $defaultCfg.Keys) {
    if ($null -ne $raw.$k) {
      if ($k -eq 'usb_whitelist') {
        $cfg[$k] = @($raw.$k | ForEach-Object { [string]$_ })
      } else {
        $cfg[$k] = $raw.$k
      }
    } else {
      $cfg[$k] = $defaultCfg[$k]
    }
  }
} else {
  $cfg = $defaultCfg
}

if ($Reset720p) {
  $keepDisk = [string]$cfg['disk_path']
  foreach ($k in $safe720pCfg.Keys) {
    $cfg[$k] = $safe720pCfg[$k]
  }
  $cfg['disk_path'] = $keepDisk
} else {
  if ($DisplayPreset -ne '') {
    $cfg['display_preset'] = $DisplayPreset
    switch ($DisplayPreset) {
      'safe-720p60'     { $cfg['guest_mode'] = '1280x720';  $cfg['guest_scale'] = 1; $cfg['refresh_hz'] = 60;  $cfg['window_mode'] = 'windowed'; $cfg['global_proxy'] = $false }
      'std-1080p60'     { $cfg['guest_mode'] = '1920x1080'; $cfg['guest_scale'] = 1; $cfg['refresh_hz'] = 60;  $cfg['window_mode'] = 'windowed';   $cfg['audio'] = $true; $cfg['network'] = $true; $cfg['clipboard'] = $true; $cfg['drag_drop'] = $true; $cfg['tools_iso'] = $true; $cfg['guest_agent'] = $true }
      'hd-1440p60'      { $cfg['guest_mode'] = '2560x1440'; $cfg['guest_scale'] = 1; $cfg['refresh_hz'] = 60;  $cfg['window_mode'] = 'windowed';   $cfg['audio'] = $true; $cfg['network'] = $true; $cfg['clipboard'] = $true; $cfg['drag_drop'] = $true; $cfg['tools_iso'] = $true; $cfg['guest_agent'] = $true }
      'hr-1440p120'     { $cfg['guest_mode'] = '2560x1440'; $cfg['guest_scale'] = 1; $cfg['refresh_hz'] = 120; $cfg['window_mode'] = 'windowed';   $cfg['audio'] = $true; $cfg['network'] = $true; $cfg['clipboard'] = $true; $cfg['drag_drop'] = $true; $cfg['tools_iso'] = $true; $cfg['guest_agent'] = $true }
      'native-1600p60'  { $cfg['guest_mode'] = '2560x1600'; $cfg['guest_scale'] = 2; $cfg['refresh_hz'] = 60;  $cfg['window_mode'] = 'windowed';   $cfg['audio'] = $true; $cfg['network'] = $true; $cfg['clipboard'] = $true; $cfg['drag_drop'] = $true; $cfg['tools_iso'] = $true; $cfg['guest_agent'] = $true }
      'native-1600p120' { $cfg['guest_mode'] = '2560x1600'; $cfg['guest_scale'] = 2; $cfg['refresh_hz'] = 120; $cfg['window_mode'] = 'windowed';   $cfg['audio'] = $true; $cfg['network'] = $true; $cfg['clipboard'] = $true; $cfg['drag_drop'] = $true; $cfg['tools_iso'] = $true; $cfg['guest_agent'] = $true }
    }
  }
  if ($Resolution -ne '') {
    $cfg['guest_mode'] = $Resolution
    if ($Resolution -in '1280x720','1920x1080') {
      $cfg['guest_scale'] = 1
    }
  }
  if ($Scale -ne '') {
    if ($Scale -eq '2' -and $cfg['guest_mode'] -notin '2560x1440','2560x1600') {
      throw 'Scale=2 (HiDPI) is only supported for 2560x1440 or 2560x1600'
    }
    $cfg['guest_scale'] = [int]$Scale
  }
  if ($RefreshHz -gt 0)  { $cfg['refresh_hz'] = $RefreshHz }
  if ($WindowMode -ne '') { $cfg['window_mode'] = $WindowMode }
  if ($DiskPath -ne '') {
    if ($DiskPath -eq 'local' -or $DiskPath -eq 'auto') {
      $cfg['disk_path'] = ''
    } else {
      $full = [System.IO.Path]::GetFullPath($DiskPath)
      if ($full -match '\\baseline\\|\\archives\\|\\evidence\\|^G:\\') {
        throw "Refused protected read-only disk path: $full"
      }
      $cfg['disk_path'] = $full
    }
  }
  if ($Clipboard      -ne '') { $cfg['clipboard']        = ($Clipboard -eq 'on') }
  if ($Network        -ne '') { $cfg['network']          = ($Network   -eq 'on') }
  if ($GlobalProxy    -ne '') { $cfg['global_proxy']     = ($GlobalProxy -eq 'on') }
  if ($GlobalProxyAddr -ne '') {
    $ga = $GlobalProxyAddr.Trim()
    if ($ga -eq 'auto' -or $ga -eq 'clear') {
      $cfg['global_proxy_addr'] = ''
    } else {
      if ($ga -notmatch '^(127\.0\.0\.1|localhost):\d{2,5}$') {
        throw "Invalid GlobalProxyAddr '$ga' (expected loopback host:port, e.g. 127.0.0.1:10808, or 'auto')"
      }
      $cfg['global_proxy_addr'] = $ga
    }
  }
  if ($NicModel       -ne '') { $cfg['nic_model']        = $NicModel }
  if ($ToolsIso       -ne '') { $cfg['tools_iso']        = ($ToolsIso  -eq 'on') }
  if ($Audio          -ne '') { $cfg['audio']            = ($Audio     -eq 'on') }
  if ($AudioBackend   -ne '') { $cfg['audio_backend']    = $AudioBackend }
  if ($AudioDevice    -ne '') { $cfg['audio_device']     = $AudioDevice }
  if ($AudioProfile   -ne '') {
    $cfg['audio_profile'] = $AudioProfile
    if ($AudioBuffer -eq 0) {
      $cfg['audio_buffer_samples'] = switch ($AudioProfile) {
        'low-latency' { 128 }
        'balanced'    { 256 }
        'stable'      { 512 }
        'studio'      { 512 }
      }
    }
  }
  if ($AudioFormat -ne '') {
    $cfg['audio_format'] = $AudioFormat
  }
  if ($AudioRate -ne '') {
    if ($AudioRate -eq 'auto') {
      $cfg['audio_auto_sample_rate'] = $true
    } else {
      $cfg['audio_sample_rate'] = [int]$AudioRate
    }
  }
  if ($AudioAutoRate -ne '')  { $cfg['audio_auto_sample_rate'] = ($AudioAutoRate -eq 'on') }
  if ($AudioBuffer -gt 0)     { $cfg['audio_buffer_samples'] = $AudioBuffer }
  if ($QemuPriority -ne '')   { $cfg['qemu_priority']        = $QemuPriority }
  if ($AudioInput -ne '')     { $cfg['audio_input']          = ($AudioInput -eq 'on') }
  if ($AudioDiagTrace -ne '') { $cfg['audio_diag_trace']     = ($AudioDiagTrace -eq 'on') }
  if ($Midi -ne '')           { $cfg['midi']                 = ($Midi -eq 'on') }
  if ($MidiPort -ge 0) {
    if ($MidiPort -lt 1024 -or $MidiPort -gt 65534) { throw 'MidiPort must be 1024..65534' }
    $cfg['midi_port'] = $MidiPort
  }
  if ($FileShare -ne '')      { $cfg['file_share']           = ($FileShare -eq 'on') }
  if ($FileSharePort -ge 0) {
    if ($FileSharePort -lt 1024 -or $FileSharePort -gt 65535) { throw 'FileSharePort must be 1024..65535' }
    $cfg['file_share_port'] = $FileSharePort
  }
  if ($DragDrop -ne '')       { $cfg['drag_drop']            = ($DragDrop -eq 'on') }
  if ($DropTarget -ne '')     { $cfg['drop_target']          = $DropTarget }
  if ($DropPort -ge 0) {
    if ($DropPort -lt 1024 -or $DropPort -gt 65535) { throw 'DropPort must be 1024..65535' }
    $cfg['drop_port'] = $DropPort
  }
  if ($DropUi -ne '')         { $cfg['drop_ui']              = ($DropUi -eq 'on') }
  if ($GuestAgent -ne '')     { $cfg['guest_agent']          = ($GuestAgent -eq 'on') }
  if ($GuestHubPort -ge 0) {
    if ($GuestHubPort -lt 1024 -or $GuestHubPort -gt 65535) { throw 'GuestHubPort must be 1024..65535' }
    $cfg['guest_hub_port'] = $GuestHubPort
  }
  if ($UsbWhitelist -ne '') {
    if ($UsbWhitelist.Trim().ToLower() -eq 'clear') {
      $cfg['usb_whitelist'] = @()
      $cfg['usb_passthrough'] = $false
    } else {
      $entries = @($UsbWhitelist -split ',' | ForEach-Object { $_.Trim().ToLower() } | Where-Object { $_ -ne '' } | Select-Object -Unique)
      Test-UsbWhitelistSafe -Entries $entries
      $cfg['usb_whitelist'] = $entries
    }
  }
  if ($UsbPassthrough -ne '') {
    if ($UsbPassthrough -eq 'on') {
      if (@($cfg['usb_whitelist']).Count -eq 0) {
        throw 'Cannot enable UsbPassthrough without an explicit safe UsbWhitelist'
      }
      Test-UsbWhitelistSafe -Entries @($cfg['usb_whitelist'])
      $cfg['usb_passthrough'] = $true
    } else {
      $cfg['usb_passthrough'] = $false
    }
  }
  if ($DebounceMs -ge 0) {
    if ($DebounceMs -gt 500) { throw 'DebounceMs must be 0..500' }
    $cfg['resize_debounce_ms'] = $DebounceMs
  }
}

if (-not $Show) {
  $json = (([pscustomobject]$cfg) | ConvertTo-Json -Depth 4) + "`r`n"
  [System.IO.File]::WriteAllText($profilePath, $json, [System.Text.UTF8Encoding]::new($false))
  Write-Output "Updated profile.json:"
}
Get-Content -Raw $profilePath
