# SVMetal — macOS Guest Networking & Optional Host Local Proxy Guide

## 1. Architecture Overview (QEMU User-Mode NAT / SLIRP)

SVMetal enables macOS guest networking using QEMU user-mode NAT (`-netdev user,id=net0,ipv6=off`) paired with a macOS-native `virtio-net-pci` adapter (no third-party macOS kexts, no Windows TAP/bridge driver installation, and no Windows Firewall modifications).

- Guest IP (DHCP): `10.0.2.15/24`
- Default Gateway / Host Loopback Alias: `10.0.2.2`
- DNS Resolver: `10.0.2.3`
- Inbound Isolation: No host listening ports are opened to LAN or the public internet by default.

## 2. Direct NAT Connectivity Check (Inside macOS)

```bash
bash /Volumes/SVMETAL_TOOLS/network/svnet-check.sh
```

## 3. Optional: Using a Windows Host Local Proxy (HTTP / HTTPS / SOCKS5)

Inside QEMU user-mode NAT, the guest IP **`10.0.2.2`** routes internally to the Windows host loopback interface **`127.0.0.1`**.

If you run a local HTTP/HTTPS/SOCKS5 proxy on your Windows host (for example on `127.0.0.1:<PORT>`):

- **Option A (Automatic via SVMetal Manager)**: Enable **Proxy Sync (`SVProxy`)** in SVMetal Manager -> **客体增强** and enter your local proxy port. Turning it off restores macOS's previous proxy settings.
- **Option B (Manual CLI inside macOS)**:

```bash
# Enable HTTP + HTTPS + SOCKS5 proxy pointing to host 127.0.0.1:<PORT>
bash /Volumes/SVMETAL_TOOLS/network/svproxy.sh on 10.0.2.2 <PORT>

# Verify connectivity
bash /Volumes/SVMETAL_TOOLS/network/svproxy.sh test 10.0.2.2 <PORT>

# Disable proxy and return to Direct NAT
bash /Volumes/SVMETAL_TOOLS/network/svproxy.sh off
```

## 4. Security Notes

- SVMetal **never** modifies Windows global proxy settings, Windows Firewall rules, or third-party proxy application configurations.
- Keeping your host proxy bound to `127.0.0.1` (instead of `0.0.0.0`) is recommended — QEMU SLIRP (`10.0.2.2:<PORT>`) still reaches `127.0.0.1:<PORT>` cleanly without exposing the proxy to your LAN.
