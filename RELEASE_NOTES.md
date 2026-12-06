# DivineVpn v1.1.2

## What's Fixed & Improved
- **Consistent Android APK Signing (Fixes "App not installed / package conflicts with existing package"):**
  - Switched Android CI & local builds from ephemeral runner-generated `debug.keystore` APKs to **Release APKs signed with a persistent repository signing certificate** (`divinevpn-signing.jks`, SHA-256 `01:EB:B4:58:25:AE:22:E3:BD:F7:D4:11:C3:6D:D9:B8:1E:B9:5A:96:58:B2:AE:2A:5B:5C:91:2C:28:09:54:8F`).
  - From `v1.1.2` onward, every new release installs **directly over your existing app** while keeping all your SQLite servers, subscriptions, bypass rules, and settings intact.
  - *(Note: If updating from v1.1.1 or earlier which was signed with an ephemeral GitHub runner debug certificate, Android requires one final clean install for v1.1.2; every version after v1.1.2 updates seamlessly in place.)*
- **Backup & Restore Settings/Servers in Android Settings:**
  - Added **Backup & Restore** (`Copy Backup`, `Share File/Text`, `Restore Backup from Clipboard`) so you can save and restore your entire SQLite profile & settings bundle in one tap.

## Assets Included
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
- **Android APKs:** `DivineVpn-arm64-v8a-release.apk`, `DivineVpn-armeabi-v7a-release.apk`, `DivineVpn-x86_64-release.apk`
