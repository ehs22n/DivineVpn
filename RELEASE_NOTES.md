# DivineVpn v1.1.6

## What's Fixed
- **Fixed Android "Package Appears to Be Invalid" Installation Error:**
  - Unified Android distribution into a single clean standalone **`DivineVpn-universal-release.apk`** (supporting `arm64-v8a`, `armeabi-v7a`, and `x86_64`), eliminating ABI-split selection mistakes and partial `lib/x86` packaging entries.
  - Removed Google Play `dependenciesInfo` signing block (`0x504b4453`), VCS metadata, baseline ART profile assets, and `v3` signature metadata, keeping clean standard **`SHA256withRSA` V2** APK signing (`minSdk = 29`, matching `v1.1.4+` keystore).
  - *(Note: If upgrading from an older debug build (`v1.0.x–v1.1.1`) or `v1.1.2`/`v1.1.3`, uninstall the old package once first after copying your backup in **Settings -> Copy Backup**; versions `v1.1.4+` share the same signing certificate and update in place.)*
- **Includes All Recent Features:**
  - Clean transparent DivineVpn logo across Android launcher, notifications, splash screen, and Desktop (`v1.1.5`).
  - CameraX QR scanner, QR share links, `dns-hosts` + TLS Fragmentation, and Hotspot/LAN VPN Share (`SQLite`).

## Assets Included
- **Android (Universal — Works on All Phones):** `DivineVpn-universal-release.apk`
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
