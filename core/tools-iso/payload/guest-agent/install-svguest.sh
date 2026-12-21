#!/bin/bash
# SVMetal Manager v0.2.0 — Unified macOS Guest Enhancement Installer (Zero Xcode CLT, GUI or CLI)
# Installs SVGuestAgent + SVClip (hotfix.1) + SVDrop + SVShare + SVAudio helper in one step.
set -euo pipefail

GUI_MODE=0
if [[ "${1:-}" == "--gui" ]]; then
  GUI_MODE=1
fi

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
ISO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
BASE_DIR="${HOME}/Library/Application Support/SVMetal"
LA_DIR="${HOME}/Library/LaunchAgents"
LOG_DIR="${HOME}/Library/Logs"
HUB_URL="http://10.0.2.2:18095"

gui_alert() {
  local title="$1"; local msg="$2"
  if [[ "$GUI_MODE" -eq 1 ]] && command -v osascript >/dev/null 2>&1; then
    /usr/bin/osascript -e "display dialog \"$msg\" with title \"$title\" buttons {\"确定\"} default button 1" >/dev/null 2>&1 || true
  else
    echo "[$title] $msg"
  fi
}

if [[ "$GUI_MODE" -eq 1 ]] && command -v osascript >/dev/null 2>&1; then
  /usr/bin/osascript -e 'display dialog "即将安装 SVMetal 统一客体增强代理 (v0.2.0)：\n\n• 双向剪贴板 (SVClip hotfix.1)\n• 窗口文件拖拽接收 (SVDrop)\n• 网络代理自动同步 (SVProxy)\n• 共享文件夹与音频诊断工具\n• 登录自启与 Windows 管理器自动协同\n\n全程无需 Xcode CLT，不关闭 SIP，可随时一键卸载。" with title "SVMetal 客体增强安装程序" buttons {"取消", "立即安装"} default button "立即安装"' >/dev/null 2>&1 || exit 0
fi

mkdir -p "$BASE_DIR" "$BASE_DIR/rollback" "$LA_DIR" "$LOG_DIR"

# 1. Copy verified scripts from ISO (or local bundle)
cp -f "$SCRIPT_DIR/svguest-agent.pl" "$BASE_DIR/svguest-agent.pl"
[[ -f "$ISO_ROOT/clipboard/svclip-agent.pl" ]]  && cp -f "$ISO_ROOT/clipboard/svclip-agent.pl"  "$BASE_DIR/svclip-agent.pl"
[[ -f "$ISO_ROOT/clipboard/svclip-ctl.sh" ]]    && cp -f "$ISO_ROOT/clipboard/svclip-ctl.sh"    "$BASE_DIR/svclip-ctl.sh"
[[ -f "$ISO_ROOT/transfer/svdrop-agent.pl" ]]   && cp -f "$ISO_ROOT/transfer/svdrop-agent.pl"   "$BASE_DIR/svdrop-agent.pl"
[[ -f "$ISO_ROOT/transfer/svdrop-ctl.sh" ]]     && cp -f "$ISO_ROOT/transfer/svdrop-ctl.sh"     "$BASE_DIR/svdrop-ctl.sh"
[[ -f "$ISO_ROOT/share/svshare-mount.sh" ]]     && cp -f "$ISO_ROOT/share/svshare-mount.sh"     "$BASE_DIR/svshare-mount.sh"
[[ -f "$ISO_ROOT/audio/svaudio-check.sh" ]]     && cp -f "$ISO_ROOT/audio/svaudio-check.sh"     "$BASE_DIR/svaudio-check.sh"
[[ -f "$ISO_ROOT/network/svproxy.sh" ]]         && cp -f "$ISO_ROOT/network/svproxy.sh"         "$BASE_DIR/svproxy.sh"
chmod 755 "$BASE_DIR"/*.pl "$BASE_DIR"/*.sh 2>/dev/null || true

# 2. Pre-flight Perl syntax checks
/usr/bin/perl -c "$BASE_DIR/svguest-agent.pl" >/dev/null
[[ -f "$BASE_DIR/svclip-agent.pl" ]] && /usr/bin/perl -c "$BASE_DIR/svclip-agent.pl" >/dev/null
[[ -f "$BASE_DIR/svdrop-agent.pl" ]] && /usr/bin/perl -c "$BASE_DIR/svdrop-agent.pl" >/dev/null

# 3. Pair securely with Windows Manager local Guest Hub (10.0.2.2:18095)
PAIR_OK=0
if command -v curl >/dev/null 2>&1; then
  TOKEN_OUT="$(curl -fsS --max-time 4 "${HUB_URL}/api/v1/pair" 2>/dev/null || true)"
  if [[ -n "$TOKEN_OUT" && "${#TOKEN_OUT}" -ge 24 ]]; then
    printf '%s\n' "$TOKEN_OUT" > "$BASE_DIR/agent.token"
    chmod 600 "$BASE_DIR/agent.token"
    PAIR_OK=1
  fi
fi

# 4. Install individual sub-service LaunchAgents (SVClip + SVDrop) cleanly with zero label conflict
[[ -f "$ISO_ROOT/clipboard/install-svclip.sh" ]] && bash "$ISO_ROOT/clipboard/install-svclip.sh" --mode perl >/dev/null 2>&1 || true
[[ -f "$ISO_ROOT/transfer/install-svdrop.sh" ]]  && bash "$ISO_ROOT/transfer/install-svdrop.sh"  >/dev/null 2>&1 || true

# 5. Install & start unified LaunchAgent com.svmetal.guestd
PLIST="$LA_DIR/com.svmetal.guestd.plist"
cat > "$PLIST" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>com.svmetal.guestd</string>
  <key>ProgramArguments</key>
  <array>
    <string>/usr/bin/perl</string>
    <string>${BASE_DIR}/svguest-agent.pl</string>
  </array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ThrottleInterval</key><integer>5</integer>
  <key>StandardOutPath</key><string>${LOG_DIR}/svguest-agent-stdout.log</string>
  <key>StandardErrorPath</key><string>${LOG_DIR}/svguest-agent-stderr.log</string>
</dict>
</plist>
EOF

UID_NUM="$(id -u)"
/bin/launchctl bootout "gui/${UID_NUM}" "$PLIST" >/dev/null 2>&1 || true
/bin/launchctl bootstrap "gui/${UID_NUM}" "$PLIST"
/bin/launchctl kickstart -k "gui/${UID_NUM}/com.svmetal.guestd" >/dev/null 2>&1 || true

if [[ "$PAIR_OK" -eq 1 ]]; then
  gui_alert "SVMetal 安装完成" "统一客体增强代理已安装并成功配对 Windows SVMetal Manager！\n\n日常使用无需再打开终端，请在 Windows 端「客体增强」页面统一管理全部功能。"
else
  gui_alert "SVMetal 已安装（等待配对）" "统一客体增强代理已安装并启动，但暂未连上 Windows 管理器 (10.0.2.2:18095)。\n\n请确认已打开 Windows SVMetal Manager v0.2.0 并启用 NAT 网络，然后重新双击本安装程序完成配对。"
fi
