#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT="$ROOT/dist/linux"

ARCH=$(uname -m)
RID="linux-x64"
SB_ARCH="amd64"
if [[ "$ARCH" == "aarch64" || "$ARCH" == "arm64" ]]; then
  RID="linux-arm64"
  SB_ARCH="arm64"
fi

echo "Publishing DivineVpn for $RID..."
dotnet publish "$ROOT/desktop/DivineVpn.Desktop/DivineVpn.Desktop.csproj" \
  -c Release -r "$RID" --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o "$OUT"

mkdir -p "$OUT/core"
if [[ -f "$ROOT/core-bin/$RID/sing-box" ]]; then
  cp "$ROOT/core-bin/$RID/sing-box" "$OUT/core/sing-box"
  chmod +x "$OUT/core/sing-box"
fi
if [[ -f "$ROOT/core-bin/$RID/xray" ]]; then
  cp "$ROOT/core-bin/$RID/xray" "$OUT/core/xray"
  chmod +x "$OUT/core/xray"
fi
chmod +x "$OUT/DivineVpn"
echo "Linux DivineVpn build ready at $OUT"
