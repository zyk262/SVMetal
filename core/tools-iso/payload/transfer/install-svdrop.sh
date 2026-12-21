#!/bin/bash
# SVMetal v0.7.9.1 — Install macOS File Drag-and-Drop Receiver Agent (Zero Xcode CLT, Zero sudo, Zero SIP change)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
APP_DIR="$HOME/Library/Application Support/SVMetal"
PLIST_DIR="$HOME/Library/LaunchAgents"
PLIST="$PLIST_DIR/com.svmetal.svdrop.plist"
LOG_FILE="$HOME/Library/Logs/svdrop-agent.log"
TARGET_OVERRIDE="${1:-}"

mkdir -p "$APP_DIR" "$PLIST_DIR" "$HOME/Library/Logs" "$HOME/SVMetal-Drops"
cp "$SCRIPT_DIR/svdrop-agent.pl" "$APP_DIR/svdrop-agent.pl"
cp "$SCRIPT_DIR/svdrop-ctl.sh" "$APP_DIR/svdrop-ctl.sh"
chmod 755 "$APP_DIR/svdrop-agent.pl" "$APP_DIR/svdrop-ctl.sh"

cat > "$PLIST" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>com.svmetal.svdrop</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/bin/perl</string>
    <string>$APP_DIR/svdrop-agent.pl</string>
  </array>
  <key>EnvironmentVariables</key>
  <dict>
    <key>SVDROP_HOST</key>
    <string>10.0.2.2</string>
    <key>SVDROP_PORT</key>
    <string>18090</string>
    <key>SVDROP_TARGET</key>
    <string>$TARGET_OVERRIDE</string>
    <key>SVDROP_LOG</key>
    <string>$LOG_FILE</string>
  </dict>
  <key>RunAtLoad</key>
  <true/>
  <key>KeepAlive</key>
  <true/>
  <key>ThrottleInterval</key>
  <integer>5</integer>
  <key>StandardOutPath</key>
  <string>$LOG_FILE</string>
  <key>StandardErrorPath</key>
  <string>$LOG_FILE</string>
</dict>
</plist>
EOF

launchctl bootout "gui/$(id -u)" "$PLIST" 2>/dev/null || true
sleep 0.3
launchctl bootstrap "gui/$(id -u)" "$PLIST"
launchctl kickstart -k "gui/$(id -u)/com.svmetal.svdrop" 2>/dev/null || true
echo "SVDrop installed & started (LaunchAgent com.svmetal.svdrop)."
echo "Manage with: $APP_DIR/svdrop-ctl.sh status|start|stop|restart|logs"
echo "Note: If macOS prompts or restricts ~/Desktop access, grant File & Folders permission in System Settings or files will safely fall back to ~/SVMetal-Drops."
