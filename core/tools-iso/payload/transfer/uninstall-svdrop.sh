#!/bin/bash
# SVMetal v0.7.9.1 — Uninstall macOS SVDrop Receiver Agent (never deletes received user files)
set -euo pipefail

PLIST="$HOME/Library/LaunchAgents/com.svmetal.svdrop.plist"
APP_DIR="$HOME/Library/Application Support/SVMetal"
LOG_FILE="$HOME/Library/Logs/svdrop-agent.log"

launchctl bootout "gui/$(id -u)" "$PLIST" 2>/dev/null || true
rm -f "$PLIST" "$APP_DIR/svdrop-agent.pl" "$APP_DIR/svdrop-ctl.sh" "$LOG_FILE"
echo "SVDrop uninstalled cleanly. Received user files in Desktop/Downloads/SVMetal-Drops were NOT touched."
