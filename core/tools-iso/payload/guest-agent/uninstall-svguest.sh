#!/bin/bash
# SVMetal Manager v0.2.0 — Clean Uninstaller for Unified macOS Guest Enhancement Agent
set -euo pipefail

GUI_MODE=0
[[ "${1:-}" == "--gui" ]] && GUI_MODE=1

UID_NUM="$(id -u)"
LA_DIR="${HOME}/Library/LaunchAgents"
BASE_DIR="${HOME}/Library/Application Support/SVMetal"

for label in com.svmetal.guestd com.svmetal.svclip com.svmetal.svdrop; do
  if [[ -f "${LA_DIR}/${label}.plist" ]]; then
    /bin/launchctl bootout "gui/${UID_NUM}" "${LA_DIR}/${label}.plist" >/dev/null 2>&1 || true
    rm -f "${LA_DIR}/${label}.plist"
  fi
done

rm -rf "$BASE_DIR"
if [[ "$GUI_MODE" -eq 1 ]] && command -v osascript >/dev/null 2>&1; then
  /usr/bin/osascript -e 'display dialog "SVMetal 统一客体增强代理及全部相关 LaunchAgent 已干净卸载。" with title "SVMetal 卸载完成" buttons {"确定"} default button 1' >/dev/null 2>&1 || true
else
  echo "SVMetal unified guest agent uninstalled cleanly."
fi
