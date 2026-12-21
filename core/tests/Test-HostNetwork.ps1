# SVMetal Core v0.8.2 — Read-Only Windows Host Network & Local Proxy Preflight Check
# Does NOT modify local proxy apps, Windows proxy settings, firewall rules, or network adapters.
param([int]$ProxyPort = 0)
$ErrorActionPreference = 'Continue'

Write-Output "=== SVMetal Core v0.8.2 Host Network & Proxy Read-Only Check ($(Get-Date -Format o)) ==="

Write-Output '--- 1. Host DNS Resolution ---'
try {
  $dns = Resolve-DnsName -Name 'www.apple.com' -Type A -ErrorAction Stop | Select-Object -First 2
  $dns | Select-Object Name, IPAddress | Format-Table -AutoSize
} catch {
  Write-Output "DNS check failed: $_"
}

Write-Output '--- 2. Optional Host Local Proxy Port Check (Read-Only) ---'
if ($ProxyPort -le 0) {
  Write-Output 'No ProxyPort specified (Direct NAT mode). Pass -ProxyPort <port> to test a local loopback proxy.'
} else {
  $listeners = @(Get-NetTCPConnection -LocalPort $ProxyPort -State Listen -ErrorAction SilentlyContinue)
  if ($listeners.Count -eq 0) {
    Write-Output "Port $ProxyPort is NOT currently listening on host (Direct NAT still works)."
  } else {
    $listeners | Select-Object LocalAddress, LocalPort, State, OwningProcess | Format-Table -AutoSize
    $tcp = New-Object System.Net.Sockets.TcpClient
    try {
      $iar = $tcp.BeginConnect('127.0.0.1', $ProxyPort, $null, $null)
      $ok = $iar.AsyncWaitHandle.WaitOne(1500, $false)
      if ($ok -and $tcp.Connected) {
        Write-Output "  Loopback 127.0.0.1:$ProxyPort TCP connect: OK (guest 10.0.2.2:$ProxyPort can reach it without opening LAN or firewall)"
      } else {
        Write-Output "  Loopback 127.0.0.1:$ProxyPort TCP connect: TIMEOUT/FAIL"
      }
    } finally {
      $tcp.Close()
    }
  }
}

Write-Output '--- 3. Security Note ---'
Write-Output 'QEMU user-mode NAT (-netdev user,id=net0,ipv6=off) binds NO host inbound ports by default.'
Write-Output 'Guest 10.0.2.2:<port> maps internally inside QEMU to host 127.0.0.1:<port>.'
Write-Output 'No Windows Firewall or host proxy settings are modified by SVMetal.'
