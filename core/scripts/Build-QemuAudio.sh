#!/usr/bin/env bash
# SVMetal Core v0.8.4.1 — Reproducible MSYS2 MINGW64 QEMU Audio Build Script
# Applies core/patches/qemu-reims-vgpu/0001..0003 onto pinned steelbrain/qemu-reims-vgpu
# commit 6770eb3195623444f7624ec2c86f2d998f54af14 and builds qemu-system-x86_64.exe
# with WHPX + DirectSound + Reims vGPU support.
#
# Run inside MSYS2 MINGW64 shell after building reims_vgpu_c.dll:
#   bash core/scripts/Build-QemuAudio.sh --reims-lib-dir <path-to-reims-release> [--jobs 8]
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CORE_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
REPO_ROOT="$(cd "$CORE_ROOT/.." && pwd)"

QEMU_URL="https://github.com/steelbrain/qemu-reims-vgpu"
QEMU_COMMIT="6770eb3195623444f7624ec2c86f2d998f54af14"
BUILD_ROOT="${REPO_ROOT}/.build/upstream"
QEMU_SRC="${BUILD_ROOT}/qemu-reims-vgpu"
QEMU_BUILD="${BUILD_ROOT}/qemu-build-mingw64"
REIMS_INC_DIR=""
REIMS_LIB_DIR=""
JOBS="${NUMBER_OF_PROCESSORS:-8}"
VERIFY_ONLY=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --build-root) BUILD_ROOT="$2"; QEMU_SRC="${BUILD_ROOT}/qemu-reims-vgpu"; QEMU_BUILD="${BUILD_ROOT}/qemu-build-mingw64"; shift 2 ;;
    --reims-inc-dir) REIMS_INC_DIR="$2"; shift 2 ;;
    --reims-lib-dir) REIMS_LIB_DIR="$2"; shift 2 ;;
    --jobs|-j) JOBS="$2"; shift 2 ;;
    --verify-patches-only) VERIFY_ONLY=1; shift ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

mkdir -p "$BUILD_ROOT"

if [[ ! -d "$QEMU_SRC/.git" ]]; then
  echo "[SVMetal] Initializing shallow clone of $QEMU_URL @ $QEMU_COMMIT"
  mkdir -p "$QEMU_SRC"
  git -C "$QEMU_SRC" init -q
  git -C "$QEMU_SRC" remote add origin "$QEMU_URL"
  git -C "$QEMU_SRC" config core.autocrlf false
  git -C "$QEMU_SRC" fetch --depth 1 origin "$QEMU_COMMIT" || git -C "$QEMU_SRC" fetch origin
fi

git -C "$QEMU_SRC" checkout --force "$QEMU_COMMIT"
git -C "$QEMU_SRC" reset --hard "$QEMU_COMMIT"
git -C "$QEMU_SRC" clean -fdx

PATCH_DIR="${CORE_ROOT}/patches/qemu-reims-vgpu"
PATCHES=(
  "0001-upstream-20261222-audio-fixes-992d4da2-to-1973cecf.patch"
  "0002-svmetal-dsound-studio-headroom.patch"
  "0003-svmetal-dsound-r2-mmcss-fade-smooth-trim.patch"
)

for p in "${PATCHES[@]}"; do
  full="${PATCH_DIR}/${p}"
  if [[ ! -f "$full" ]]; then
    echo "ERROR: Missing patch $full" >&2
    exit 1
  fi
  if git -C "$QEMU_SRC" apply --ignore-whitespace --reverse --check "$full" 2>/dev/null; then
    echo "[SVMetal] Patch SKIP (already present): $p"
    continue
  fi
  git -C "$QEMU_SRC" apply --ignore-whitespace --check "$full"
  git -C "$QEMU_SRC" apply --ignore-whitespace "$full"
  echo "[SVMetal] Patch APPLIED: $p"
done

if [[ "$VERIFY_ONLY" -eq 1 ]]; then
  echo "[SVMetal] QEMU audio patch stack verification PASS ($QEMU_COMMIT)."
  exit 0
fi

if [[ -z "$REIMS_INC_DIR" ]]; then
  REIMS_INC_DIR="${BUILD_ROOT}/reims-vgpu/crates/reims-vgpu-c/include"
fi
if [[ ! -d "$REIMS_INC_DIR" ]]; then
  echo "ERROR: Reims C headers not found at $REIMS_INC_DIR. Run core/scripts/Build-SVMetalCore.ps1 first or pass --reims-inc-dir." >&2
  exit 1
fi
if [[ -z "$REIMS_LIB_DIR" ]]; then
  echo "ERROR: Pass --reims-lib-dir <dir-containing-reims_vgpu_c.dll.lib-or-dll>." >&2
  exit 1
fi

mkdir -p "$QEMU_BUILD"
cd "$QEMU_BUILD"

"$QEMU_SRC/configure" \
  --target-list=x86_64-softmmu \
  --enable-whpx \
  --enable-dsound \
  --enable-reims-vgpu \
  --disable-docs \
  --disable-gtk \
  --disable-sdl \
  --extra-cflags="-I${REIMS_INC_DIR}" \
  --extra-ldflags="-L${REIMS_LIB_DIR}"

ninja -j "$JOBS" qemu-system-x86_64.exe

OUT_BIN="${CORE_ROOT}/work/qemu/bin"
mkdir -p "$OUT_BIN"
cp -f "$QEMU_BUILD/qemu-system-x86_64.exe" "$OUT_BIN/qemu-system-x86_64.exe"
SHA="$(sha256sum "$OUT_BIN/qemu-system-x86_64.exe" | awk '{print $1}')"
echo "[SVMetal] Built & staged $OUT_BIN/qemu-system-x86_64.exe (sha256=$SHA)"
