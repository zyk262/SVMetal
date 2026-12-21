#!/bin/bash
# SVMetal v0.7.9 — Mount/Unmount Windows Host Local WebDAV Share in macOS
# Requires Windows profile: -Network on -FileShare on
#
# Usage:
#   ./svshare-mount.sh mount [10.0.2.2] [18080]
#   ./svshare-mount.sh unmount
#   ./svshare-mount.sh status

set -euo pipefail
CMD="${1:-mount}"
HOST="${2:-10.0.2.2}"
PORT="${3:-18080}"
MNT="${HOME}/SVMetal-Share"

case "$CMD" in
  mount)
    mkdir -p "$MNT"
    if mount | grep -q "on ${MNT} "; then
      echo "Already mounted at ${MNT}"
      exit 0
    fi
    echo "Mounting http://${HOST}:${PORT}/ -> ${MNT} ..."
    mount_webdav -i "http://${HOST}:${PORT}/" "$MNT"
    echo "Mounted! Open in Finder: open \"$MNT\""
    ;;
  unmount)
    if mount | grep -q "on ${MNT} "; then
      umount "$MNT" || diskutil unmount "$MNT"
      echo "Unmounted ${MNT}"
    else
      echo "Not mounted."
    fi
    ;;
  status)
    mount | grep -E "webdav|SVMetal-Share" || echo "Not mounted."
    ;;
  *)
    echo "Usage: $0 {mount [host] [port]|unmount|status}" >&2
    exit 2
    ;;
esac
