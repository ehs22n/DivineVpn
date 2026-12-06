# DivineVpn v1.1.4

## What's Fixed
- **Fixed Android "Package Appears to Be Invalid" Install Error:**
  - Switched signing certificate to **`SHA256withRSA`** and explicitly enabled **APK Signature Schemes v1 + v2 + v3** (`enableV1Signing`, `enableV2Signing`, `enableV3Signing`) so stock Android, MIUI/HyperOS, Samsung OneUI, and file managers all validate and install the package cleanly.
  - Added **`DivineVpn-universal-release.apk`** (`isUniversalApk = true`) alongside ABI-specific APKs (`arm64-v8a`, `armeabi-v7a`, `x86_64`), eliminating `INSTALL_FAILED_NO_MATCHING_ABIS` errors if an incompatible ABI split was chosen.
  - Disabled release resource path shortening (`android.enableResourceOptimizations=false`) for maximum Android PackageParser compatibility.
  - *(Note: If you currently have an older debug/v1.1.2/v1.1.3 build installed, uninstall it once before installing v1.1.4; use Settings -> Copy Backup first if needed. Every version from v1.1.4+ installs directly in place.)*
- **Includes All Recent Improvements:**
  - Full-screen Android CameraX QR scanner + Phone-to-Phone QR share links (`v1.1.3`).
  - Instant `dns-hosts` pre-resolution + TLS Fragmentation for maximum VPN stability (`v1.1.1`).
  - Hotspot & LAN VPN Share (`SQLite`), Remove Failed servers, Backup & Restore (`v1.1.2`).

## Assets Included
- **Android Universal (Recommended if unsure):** `DivineVpn-universal-release.apk`
- **Android ABI Splits:** `DivineVpn-arm64-v8a-release.apk`, `DivineVpn-armeabi-v7a-release.apk`, `DivineVpn-x86_64-release.apk`
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
