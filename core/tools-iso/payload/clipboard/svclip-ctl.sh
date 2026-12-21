#!/bin/bash
# SVMetal v0.7.9.1-hotfix.1 — Manage macOS Guest Clipboard Agent (status/start/stop/restart/logs)
set -euo pipefail

UID_NUM="$(id -u)"
LABEL="com.svmetal.svclip"
PLIST_PATH="$HOME/Library/LaunchAgents/${LABEL}.plist"
LOG_PATH="$HOME/Library/Logs/svclip-agent.log"
ERR_PATH="$HOME/Library/Logs/svclip-agent-stderr.log"

cmd="${1:-status}"
case "$cmd" in
  status)
    echo "=== LaunchAgent status ==="
    launchctl print "gui/${UID_NUM}/${LABEL}" 2>/dev/null | grep -E 'state =|pid =|runs =|last exit' || echo "Not loaded"
    echo "=== Serial device ==="
    ls -l /dev/cu.usbserial* 2>/dev/null || echo "No /dev/cu.usbserial* found"
    ;;
  start)
    if [[ ! -f "$PLIST_PATH" ]]; then
      echo "Not installed. Run ./install-svclip.sh first." >&2
      exit 1
    fi
    launchctl bootstrap "gui/${UID_NUM}" "$PLIST_PATH" 2>/dev/null || true
    launchctl kickstart -k "gui/${UID_NUM}/${LABEL}"
    echo "Started $LABEL"
    ;;
  stop)
    launchctl bootout "gui/${UID_NUM}" "$PLIST_PATH" 2>/dev/null || true
    echo "Stopped $LABEL"
    ;;
  restart)
    launchctl bootout "gui/${UID_NUM}" "$PLIST_PATH" 2>/dev/null || true
    sleep 0.3
    launchctl bootstrap "gui/${UID_NUM}" "$PLIST_PATH"
    launchctl kickstart -k "gui/${UID_NUM}/${LABEL}"
    echo "Restarted $LABEL"
    ;;
  logs)
    echo "=== $LOG_PATH ==="
    if [[ -f "$LOG_PATH" ]]; then
      tail -n 40 "$LOG_PATH"
    else
      echo "No log file at $LOG_PATH"
    fi
    if [[ -s "$ERR_PATH" ]]; then
      echo "=== $ERR_PATH ==="
      tail -n 20 "$ERR_PATH"
    fi
    ;;
  *)
    echo "Usage: $0 {status|start|stop|restart|logs}" >&2
    exit 2
    ;;
esac
