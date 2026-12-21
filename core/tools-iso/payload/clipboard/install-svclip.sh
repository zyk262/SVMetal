#!/bin/bash
# SVMetal v0.7.9.1-hotfix.1 — Install macOS Guest Clipboard Agent (User LaunchAgent, NO sudo, NO SIP changes)
#
# Supports two engines sharing the exact same protocol:
#   - perl  (DEFAULT zero-dependency engine: uses built-in /usr/bin/perl + pbcopy/pbpaste;
#            NO Xcode Command Line Tools required!)
#   - swift (Optional native AppKit NSPasteboard engine when Xcode CLT is already installed)
#
# Usage:
#   ./install-svclip.sh                  # Auto-select (Swift if Xcode CLT ready, else zero-CLT Perl)
#   ./install-svclip.sh --mode perl      # Force zero-CLT Perl engine
#   ./install-svclip.sh --mode swift     # Force native Swift build (requires Xcode CLT)
#   ./install-svclip.sh --foreground     # Run in foreground for live metadata debugging

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
APP_DIR="$HOME/Library/Application Support/SVMetal"
BIN_PATH="$APP_DIR/svclip-agent"
CTL_PATH="$APP_DIR/svclip-ctl.sh"
PLIST_DIR="$HOME/Library/LaunchAgents"
PLIST_PATH="$PLIST_DIR/com.svmetal.svclip.plist"
LOG_PATH="$HOME/Library/Logs/svclip-agent.log"
ERR_PATH="$HOME/Library/Logs/svclip-agent-stderr.log"

MODE="auto"
FOREGROUND=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --mode)
      MODE="${2:-auto}"
      shift 2
      ;;
    --foreground)
      FOREGROUND=1
      shift
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 2
      ;;
  esac
done

has_real_swiftc() {
  # Check xcode-select -p first so calling swiftc never triggers macOS CLT download popup!
  xcode-select -p >/dev/null 2>&1 && command -v swiftc >/dev/null 2>&1
}

SELECTED="$MODE"
if [[ "$MODE" == "auto" ]]; then
  if has_real_swiftc; then
    SELECTED="swift"
  else
    SELECTED="perl"
  fi
fi

mkdir -p "$APP_DIR" "$PLIST_DIR" "$HOME/Library/Logs"

if [[ "$SELECTED" == "swift" ]]; then
  if ! has_real_swiftc; then
    echo "ERROR: --mode swift requires Xcode Command Line Tools. Run without --mode or use --mode perl." >&2
    exit 1
  fi
  echo "[1/3] Building native Swift clipboard agent -> $BIN_PATH"
  swiftc -O -framework AppKit -framework CryptoKit "$SCRIPT_DIR/SVClipAgent.swift" -o "$BIN_PATH"
  chmod +x "$BIN_PATH"
elif [[ "$SELECTED" == "perl" ]]; then
  echo "[1/3] Installing zero-dependency Perl clipboard agent (v0.7.9.1-hotfix.1) -> $BIN_PATH"
  cp -f "$SCRIPT_DIR/svclip-agent.pl" "$BIN_PATH"
  chmod +x "$BIN_PATH"
  /usr/bin/perl -c "$BIN_PATH"
else
  echo "ERROR: Unsupported mode '$SELECTED' (use auto, perl, or swift)" >&2
  exit 2
fi

if [[ -f "$SCRIPT_DIR/svclip-ctl.sh" ]]; then
  cp -f "$SCRIPT_DIR/svclip-ctl.sh" "$CTL_PATH"
  chmod +x "$CTL_PATH"
fi

if [[ "$FOREGROUND" -eq 1 ]]; then
  echo "Running $SELECTED engine in foreground (Ctrl+C to stop)..."
  if [[ "$SELECTED" == "perl" ]]; then
    exec /usr/bin/perl "$BIN_PATH" --stderr
  else
    exec "$BIN_PATH" --stderr
  fi
fi

echo "[2/3] Writing user LaunchAgent -> $PLIST_PATH"
if [[ "$SELECTED" == "perl" ]]; then
  PROG_ARGS="    <string>/usr/bin/perl</string>
    <string>${BIN_PATH}</string>
    <string>--log</string>
    <string>${LOG_PATH}</string>"
else
  PROG_ARGS="    <string>${BIN_PATH}</string>
    <string>--log</string>
    <string>${LOG_PATH}</string>"
fi

cat > "$PLIST_PATH" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key>
  <string>com.svmetal.svclip</string>
  <key>ProgramArguments</key>
  <array>
${PROG_ARGS}
  </array>
  <key>RunAtLoad</key>
  <true/>
  <key>KeepAlive</key>
  <true/>
  <key>ThrottleInterval</key>
  <integer>5</integer>
  <key>ProcessType</key>
  <string>Interactive</string>
  <key>StandardOutPath</key>
  <string>${ERR_PATH}</string>
  <key>StandardErrorPath</key>
  <string>${ERR_PATH}</string>
</dict>
</plist>
EOF

echo "[3/3] Starting LaunchAgent com.svmetal.svclip ($SELECTED engine)..."
UID_NUM="$(id -u)"
launchctl bootout "gui/${UID_NUM}" "$PLIST_PATH" 2>/dev/null || true
sleep 0.4
launchctl bootstrap "gui/${UID_NUM}" "$PLIST_PATH"
launchctl kickstart -k "gui/${UID_NUM}/com.svmetal.svclip"

sleep 1.5
echo ""
echo "DONE! Installed com.svmetal.svclip (v0.7.9.1-hotfix.1, engine=$SELECTED)."
echo "=== LaunchAgent status ==="
launchctl print "gui/${UID_NUM}/com.svmetal.svclip" 2>/dev/null | grep -E 'state =|pid =|runs =|last exit' || true
echo "=== Recent metadata log ==="
tail -n 10 "$LOG_PATH" 2>/dev/null || true
if [[ -s "$ERR_PATH" ]]; then
  echo "=== Stderr log ==="
  tail -n 10 "$ERR_PATH" 2>/dev/null || true
fi
echo "Control script: $CTL_PATH {status|start|stop|restart|logs}"
