#!/bin/bash
# SVMetal v0.7.9.1 — Control helper for macOS SVDrop Receiver Agent
set -euo pipefail

PLIST="$HOME/Library/LaunchAgents/com.svmetal.svdrop.plist"
LOG_FILE="$HOME/Library/Logs/svdrop-agent.log"
UID_NUM="$(id -u)"
CMD="${1:-status}"

case "$CMD" in
  status)
    launchctl print "gui/$UID_NUM/com.svmetal.svdrop" 2>/dev/null | head -n 25 || echo "com.svmetal.svdrop is not loaded"
    ;;
  start)
    launchctl bootstrap "gui/$UID_NUM" "$PLIST"
    echo "Started com.svmetal.svdrop"
    ;;
  stop)
    launchctl bootout "gui/$UID_NUM" "$PLIST" 2>/dev/null || true
    echo "Stopped com.svmetal.svdrop"
    ;;
  restart)
    launchctl bootout "gui/$UID_NUM" "$PLIST" 2>/dev/null || true
    launchctl bootstrap "gui/$UID_NUM" "$PLIST"
    echo "Restarted com.svmetal.svdrop"
    ;;
  logs)
    tail -n 40 "$LOG_FILE" 2>/dev/null || echo "No log yet: $LOG_FILE"
    ;;
  *)
    echo "Usage: $0 {status|start|stop|restart|logs}"
    exit 2
    ;;
esac
