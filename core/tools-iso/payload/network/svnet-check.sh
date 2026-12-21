#!/bin/bash
# SVMetal v0.7.8 — macOS Guest Network & Host Proxy Diagnostic Tool (Read-only)
# Checks NIC enumeration, DHCP lease (10.0.2.15), gateway (10.0.2.2), DNS (10.0.2.3),
# direct HTTPS, and host local proxy proxy reachability (10.0.2.2:<PORT>).

set -u
PROXY_HOST="${1:-10.0.2.2}"
PROXY_PORT="${2:-0}"
OUT="${HOME}/Desktop/svnet-diag.txt"

{
  echo "=== SVMetal v0.7.8 macOS Network Diagnostic ==="
  date
  echo ""
  echo "--- 1. System & Hardware Ports ---"
  sw_vers 2>/dev/null || true
  networksetup -listallhardwareports 2>/dev/null || true
  echo ""
  echo "--- 2. Active Interfaces (ifconfig) ---"
  ifconfig en0 2>/dev/null || ifconfig -a 2>/dev/null || true
  echo ""
  echo "--- 3. DHCP & Routing Table ---"
  ipconfig getpacket en0 2>/dev/null | grep -E 'yiaddr|subnet_mask|router|domain_name_server' || echo "(no en0 DHCP packet)"
  netstat -rn -f inet 2>/dev/null | head -n 15 || true
  echo ""
  echo "--- 4. DNS Configuration ---"
  scutil --dns 2>/dev/null | grep -E 'nameserver\[|domain' | head -n 15 || true
  echo ""
  echo "--- 5. Host Gateway & Proxy Port Reachability ---"
  echo -n "TCP ${PROXY_HOST}:${PROXY_PORT} -> "
  if nc -z -w 3 "${PROXY_HOST}" "${PROXY_PORT}" 2>/dev/null; then
    echo "REACHABLE"
  else
    echo "UNREACHABLE (check local proxy is running on Windows host)"
  fi
  echo ""
  echo "--- 6. Direct DNS & HTTPS Check ---"
  curl -sS -I --max-time 8 --noproxy '*' https://www.apple.com 2>&1 | head -n 5 || echo "Direct HTTPS failed"
  echo ""
  echo "--- 7. Proxy HTTPS Check (via http://${PROXY_HOST}:${PROXY_PORT}) ---"
  curl -sS -I --max-time 8 -x "http://${PROXY_HOST}:${PROXY_PORT}" https://www.apple.com 2>&1 | head -n 5 || echo "HTTP Proxy check failed"
  echo ""
  echo "--- 8. Proxy SOCKS5 Check (via socks5h://${PROXY_HOST}:${PROXY_PORT}) ---"
  curl -sS -I --max-time 8 --socks5-hostname "${PROXY_HOST}:${PROXY_PORT}" https://www.apple.com 2>&1 | head -n 5 || echo "SOCKS5 Proxy check failed"
  echo ""
  echo "=== Diagnostic saved to ${OUT} ==="
} | tee "${OUT}"
