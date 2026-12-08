# DivineVpn v1.1.9

## What's New
- **Splash Screen VPN Conflict & Environment Health Checks (Desktop & Android):**
  - Detects active external/conflicting VPN adapters and processes (e.g., WireGuard, OpenVPN, HydraTunnel, v2rayN, Hiddify, Clash, Nekobox, Android `TRANSPORT_VPN`) during Splash startup before entering the app.
  - Checks external system proxy overrides, physical internet availability, local proxy/API port conflicts (`19090` / `10808`), and missing `sing-box` core binary on Desktop, as well as internet connectivity and battery optimization status on Android.
  - Pauses on an interactive Splash alert card with **Re-check**, **VPN Settings** (Android), **Continue Anyway**, and **Exit** (Desktop) actions when conflicts or network issues are detected.
- **Includes all `v1.1.8` features:**
  - `divine://v1.` AES-256-GCM exclusive config & subscription encryption, SNI-filter direct-IP subscription fallback, and Desktop Proxy-mode `auto_detect_interface` fix.

## Assets Included
- **Android (Universal):** `DivineVpn-universal-release.apk`
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
