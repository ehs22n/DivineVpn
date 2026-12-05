# DivineVpn v1.1.0

## What's New
- **Phone-to-Phone QR Code Sharing & Built-in QR Scanner (Android):**
  - Every server config on Phone 1 generates a clean, scannable QR code (including configs imported from Clash YAML, WireGuard `.conf`, or raw JSON via full `ShareLinkSerializer` URI reconstruction), with Copy Link and Android Share sheet actions.
  - Added a built-in **Scan QR** CameraX + ZXing scanner dialog accessible from both **Overview** and **Servers**, featuring live reticle framing, flashlight toggle, and **Pick Image** from gallery/screenshots so a second phone can scan and import a config or subscription immediately.
- **Hotspot & LAN VPN Share (SQLite-Persisted, Android):**
  - Share the active VPN tunnel over HTTP & SOCKS5 with devices connected to your phone's hotspot; settings persist in SQLite (`DivineVpn.db`) and load at startup during the splash screen.
- **Prune Unreachable Servers (Android & Desktop):**
  - Added **Remove Failed** in the **Servers** tab to automatically clean up unreachable configs that fail ping.
- **1-Click Self-Updater & Post-Connect Release Check:**
  - Automatically retries GitHub Release update checks once the VPN tunnel connects, with 1-click update installation and restart on Windows.

## Assets Included
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
- **Android APKs:** `DivineVpn-arm64-v8a-debug.apk`, `DivineVpn-armeabi-v7a-debug.apk`, `DivineVpn-x86_64-debug.apk`
