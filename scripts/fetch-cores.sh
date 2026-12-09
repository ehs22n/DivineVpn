#!/usr/bin/env bash
set -euo pipefail

TARGET="${1:-all}"
SING_BOX_VERSION="${SING_BOX_VERSION:-1.14.7}"
XRAY_VERSION="${XRAY_VERSION:-26.11.9}"
HEV_VERSION="${HEV_VERSION:-2.20.0}"

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TMP="$ROOT/core-bin/_tmp"
mkdir -p "$TMP"

if [[ "$TARGET" == "all" || "$TARGET" == "linux" ]]; then
  mkdir -p "$ROOT/core-bin/linux-x64"
  curl -fsSL "https://github.com/SagerNet/sing-box/releases/download/v${SING_BOX_VERSION}/sing-box-${SING_BOX_VERSION}-linux-amd64.tar.gz" -o "$TMP/linux.tar.gz"
  tar -xzf "$TMP/linux.tar.gz" -C "$TMP"
  cp "$TMP/sing-box-${SING_BOX_VERSION}-linux-amd64/sing-box" "$ROOT/core-bin/linux-x64/sing-box"
  chmod +x "$ROOT/core-bin/linux-x64/sing-box"

  curl -fsSL "https://github.com/XTLS/Xray-core/releases/download/v${XRAY_VERSION}/Xray-linux-64.zip" -o "$TMP/xray-linux.zip"
  unzip -qo "$TMP/xray-linux.zip" -d "$TMP/xray-linux"
  cp "$TMP/xray-linux/xray" "$ROOT/core-bin/linux-x64/xray"
  chmod +x "$ROOT/core-bin/linux-x64/xray"
fi

if [[ "$TARGET" == "all" || "$TARGET" == "android" ]]; then
  mkdir -p "$ROOT/android/app/libs"
  curl -fsSL "https://github.com/heiher/hev-socks5-tunnel/releases/download/${HEV_VERSION}/hev-socks5-tunnel.aar" -o "$ROOT/android/app/libs/hev-socks5-tunnel.aar"

  for pair in "arm64:arm64-v8a" "arm:armeabi-v7a" "amd64:x86_64"; do
    arch="${pair%%:*}"
    abi="${pair##*:}"
    curl -fsSL "https://github.com/SagerNet/sing-box/releases/download/v${SING_BOX_VERSION}/sing-box-${SING_BOX_VERSION}-android-${arch}.tar.gz" -o "$TMP/android-${arch}.tar.gz"
    tar -xzf "$TMP/android-${arch}.tar.gz" -C "$TMP"
    mkdir -p "$ROOT/android/app/src/main/jniLibs/${abi}"
    cp "$TMP/sing-box-${SING_BOX_VERSION}-android-${arch}/sing-box" "$ROOT/android/app/src/main/jniLibs/${abi}/libsing-box.so"
  done

  for xpair in "arm64-v8a:arm64-v8a" "amd64:x86_64"; do
    xarch="${xpair%%:*}"
    abi="${xpair##*:}"
    curl -fsSL "https://github.com/XTLS/Xray-core/releases/download/v${XRAY_VERSION}/Xray-android-${xarch}.zip" -o "$TMP/xray-android-${xarch}.zip"
    unzip -qo "$TMP/xray-android-${xarch}.zip" -d "$TMP/xray-android-${xarch}"
    mkdir -p "$ROOT/android/app/src/main/jniLibs/${abi}"
    cp "$TMP/xray-android-${xarch}/xray" "$ROOT/android/app/src/main/jniLibs/${abi}/libxray.so"
  done
fi

rm -rf "$TMP"
echo "Fetched sing-box + Xray core binaries for target: $TARGET"
