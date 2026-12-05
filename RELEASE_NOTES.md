# DivineVpn v1.0.2

## Highlights
- **Hotspot & LAN VPN Share (Android):** Share your active VPN tunnel with other devices connected to your mobile hotspot or local Wi-Fi/USB tether over HTTP and SOCKS5 (`0.0.0.0:<port>`). Settings are persisted in SQLite (`DivineVpn.db`) and loaded automatically during startup on the splash screen.
- **Prune Unreachable Servers (Android & Desktop):** Added a **Remove Failed** action in the **Servers** tab to automatically clean up server configs that fail TCP ping (`latency <= 0`), while preserving or re-selecting a working node.
- **1-Click Self-Updater & Post-Connect Update Check:** Both Desktop and Android now automatically retry the GitHub Release update check once the VPN tunnel connects if the initial splash check was blocked. Windows adds 1-click download, extraction, tunnel shutdown, replacement, and restart.
- **CI/CD Branch + Version Dispatch:** GitHub Actions supports both manual `workflow_dispatch` (select branch + enter `version_tag`) and automatic `v*` tag releases across Windows, Linux, and Android.

## Assets Included
- **Windows (x64):** `DivineVpn-win-x64.zip` (portable self-contained binary + `sing-box.exe`)
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz` (self-contained binary + `sing-box` + `.desktop` entry)
- **Android APKs:** `DivineVpn-arm64-v8a-debug.apk`, `DivineVpn-armeabi-v7a-debug.apk`, `DivineVpn-x86_64-debug.apk`
