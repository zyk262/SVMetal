#!/bin/bash
# SVMetal v0.7.8 — macOS Guest Proxy Switcher (Direct vs Windows Host local proxy via QEMU NAT 10.0.2.2:<PORT>)
#
# Usage:
#   ./svproxy.sh status                   # Show current macOS system proxy settings
#   ./svproxy.sh on [10.0.2.2] <port>    # Enable HTTP + HTTPS + SOCKS5 proxy to Windows host
#   ./svproxy.sh off                      # Disable all proxies (switch back to Direct NAT)
#   ./svproxy.sh test [10.0.2.2] <port>  # Test both HTTP and SOCKS5 proxy endpoints with curl

set -euo pipefail

CMD="${1:-status}"
HOST="${2:-10.0.2.2}"
PORT="${3:-0}"

detect_service() {
  local svc
  svc="$(networksetup -listallnetworkservices 2>/dev/null | grep -v '^\*' | grep -Ei 'Ethernet|LAN|VirtIO|Thunderbolt' | head -n 1 || true)"
  if [[ -z "$svc" ]]; then
    svc="$(networksetup -listallnetworkservices 2>/dev/null | tail -n +2 | grep -v '^\*' | head -n 1 || true)"
  fi
  if [[ -z "$svc" ]]; then
    echo "ERROR: No active macOS network service found. Ensure Windows profile has -Network on." >&2
    exit 1
  fi
  echo "$svc"
}

SVC="$(detect_service)"

case "$CMD" in
  status)
    echo "Network Service: $SVC"
    echo "--- HTTP Proxy ---"
    networksetup -getwebproxy "$SVC"
    echo "--- HTTPS Proxy ---"
    networksetup -getsecurewebproxy "$SVC"
    echo "--- SOCKS5 Proxy ---"
    networksetup -getsocksfirewallproxy "$SVC"
    echo "--- Bypass Domains ---"
    networksetup -getproxybypassdomains "$SVC"
    ;;
  on)
    echo "Enabling HTTP/HTTPS/SOCKS5 proxy on '$SVC' -> ${HOST}:${PORT} ..."
    networksetup -setwebproxy "$SVC" "$HOST" "$PORT"
    networksetup -setsecurewebproxy "$SVC" "$HOST" "$PORT"
    networksetup -setsocksfirewallproxy "$SVC" "$HOST" "$PORT"
    networksetup -setwebproxystate "$SVC" on
    networksetup -setsecurewebproxystate "$SVC" on
    networksetup -setsocksfirewallproxystate "$SVC" on
    networksetup -setproxybypassdomains "$SVC" "localhost" "127.0.0.1" "*.local" "169.254/16" "10.0.2.0/24"
    echo "DONE! Proxy enabled. Note: terminal tools may also use:"
    echo "  export http_proxy=http://${HOST}:${PORT} https_proxy=http://${HOST}:${PORT} all_proxy=socks5h://${HOST}:${PORT}"
    ;;
  off)
    echo "Disabling proxies on '$SVC' (Direct NAT mode) ..."
    networksetup -setwebproxystate "$SVC" off
    networksetup -setsecurewebproxystate "$SVC" off
    networksetup -setsocksfirewallproxystate "$SVC" off
    echo "DONE! Switched back to Direct NAT mode."
    ;;
  test)
    echo "Testing host proxy ${HOST}:${PORT} ..."
    echo -n "[HTTP/HTTPS] "
    curl -sS -I --max-time 8 -x "http://${HOST}:${PORT}" https://www.apple.com | head -n 1 || echo "FAILED"
    echo -n "[SOCKS5]     "
    curl -sS -I --max-time 8 --socks5-hostname "${HOST}:${PORT}" https://www.apple.com | head -n 1 || echo "FAILED"
    ;;
  *)
    echo "Usage: $0 {status|on [host] [port]|off|test [host] [port]}" >&2
    exit 2
    ;;
esac
