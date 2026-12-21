#!/bin/bash
# SVMetal v0.7.8 — Uninstall macOS Guest Clipboard Agent cleanly
set -euo pipefail

UID_NUM="$(id -u)"
PLIST_PATH="$HOME/Library/LaunchAgents/com.svmetal.svclip.plist"
APP_DIR="$HOME/Library/Application Support/SVMetal"
BIN_PATH="$APP_DIR/svclip-agent"
LOG_PATH="$HOME/Library/Logs/svclip-agent.log"

echo "Stopping LaunchAgent..."
launchctl bootout "gui/${UID_NUM}" "$PLIST_PATH" 2>/dev/null || true
pkill -f "svclip-agent" 2>/dev/null || true

echo "Removing files..."
rm -f "$PLIST_PATH" "$BIN_PATH" "$LOG_PATH"
rmdir "$APP_DIR" 2>/dev/null || true

echo "DONE! SVMetal macOS clipboard agent completely removed."
