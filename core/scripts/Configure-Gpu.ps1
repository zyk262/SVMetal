# SVMetal Core — Interactive NVIDIA GPU Selector (writes local core/config/gpu.json; never committed to Git)
param(
  [string]$GpuUuid = '',
  [int]$MaxTempC = 72,
  [int]$MaxAvgPowerW = 120,
  [int]$MaxInstPowerW = 145
)
$ErrorActionPreference = 'Stop'

$nvidiaSmi = Join-Path $env:windir 'System32\nvidia-smi.exe'
if (!(Test-Path $nvidiaSmi)) {
  $cmd = Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue
  if ($cmd) { $nvidiaSmi = $cmd.Source } else { throw 'nvidia-smi.exe not found. Install an NVIDIA Vulkan driver first.' }
}

$raw = & $nvidiaSmi --query-gpu=index,name,uuid,pci.device_id,pci.bus_id,pcie.link.width.current --format=csv,noheader,nounits
if ($LASTEXITCODE -ne 0 -or -not $raw) { throw 'Failed to query NVIDIA GPUs via nvidia-smi.' }

$gpus = @()
foreach ($line in @($raw)) {
  if ([string]::IsNullOrWhiteSpace($line)) { continue }
  $parts = $line -split ',\s*'
  if ($parts.Count -lt 6) { continue }
  $devHex = $parts[3].Trim().ToUpper() -replace '^0X',''
  # nvidia-smi pci.device_id format: DDDDVVVV (e.g. 2D0410DE -> 10de:2d04)
  $venDev = if ($devHex.Length -eq 8) { "$($devHex.Substring(4,4).ToLower()):$($devHex.Substring(0,4).ToLower())" } else { '' }
  $gpus += [pscustomobject]@{
    Index = [int]$parts[0].Trim()
    Name = $parts[1].Trim()
    Uuid = $parts[2].Trim()
    NvidiaSmiDeviceId = $devHex
    PciVendorDevice = $venDev
    PciBusId = $parts[4].Trim()
    LinkWidth = "$($parts[5].Trim())x"
  }
}

if ($gpus.Count -eq 0) { throw 'No NVIDIA GPUs detected.' }

$selected = $null
if ($GpuUuid) {
  $selected = $gpus | Where-Object { $_.Uuid -eq $GpuUuid } | Select-Object -First 1
  if (-not $selected) { throw "GPU UUID not found: $GpuUuid" }
} elseif ($gpus.Count -eq 1) {
  $selected = $gpus[0]
} else {
  Write-Output 'Detected NVIDIA GPUs:'
  $gpus | Format-Table Index, Name, Uuid, PciVendorDevice, PciBusId, LinkWidth -AutoSize
  $choice = Read-Host 'Enter GPU Index to lock for SVMetal'
  $selected = $gpus | Where-Object { $_.Index -eq [int]$choice } | Select-Object -First 1
  if (-not $selected) { throw "Invalid GPU index: $choice" }
}

$coreRoot = Split-Path $PSScriptRoot -Parent
$outPath = Join-Path $coreRoot 'config\gpu.json'
$obj = [ordered]@{
  name = $selected.Name
  uuid = $selected.Uuid
  pci_vendor_device = $selected.PciVendorDevice
  nvidia_smi_pci_device_id = $selected.NvidiaSmiDeviceId
  pci_bus_id = $selected.PciBusId
  expected_pcie_min_gen = 1
  expected_pcie_width = ''
  max_temp_c = $MaxTempC
  max_avg_power_w = $MaxAvgPowerW
  max_inst_power_w = $MaxInstPowerW
  idle_max_util_pct = 10
  idle_max_power_w = 45
}
$obj | ConvertTo-Json -Depth 4 | Set-Content -Path $outPath -Encoding UTF8
Write-Output "Saved local GPU lock config (gitignored): $outPath"
Write-Output "  Name:   $($selected.Name)"
Write-Output "  UUID:   $($selected.Uuid)"
Write-Output "  PCI ID: $($selected.PciVendorDevice) ($($selected.NvidiaSmiDeviceId)) @ $($selected.PciBusId)"
