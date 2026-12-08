# DivineVpn v1.1.8

## What's New
- **DivineVpn-Exclusive Encrypted Configs & Subscriptions (`divine://v1.`):**
  - Added cross-platform **AES-256-GCM** payload encryption/decryption (`DivineCodec`) across Desktop (`DivineVpn.Core`) and Android (`com.divinevpn.app`).
  - Encrypted subscriptions and single `divine://v1.` links decrypt seamlessly inside DivineVpn while remaining unreadable to third-party VPN clients and browsers.
  - Exported/copied `RawShareLink` values and QR shares from encrypted imports remain locked in `divine://v1.` format.
- **Resilient Subscription Fetching (SNI DPI Fallback):**
  - Added automatic direct-IP HTTPS fallback (while keeping strict TLS verification) in `SubscriptionService` (Desktop) and `AppRepository` (Android) when an ISP drops SNI-filtered domains during subscription refresh.
- **Desktop Proxy-Mode Routing Fix:**
  - Restricted `auto_detect_interface: true` in `SingBoxConfigGenerator` to `TUN` mode only, preventing outbound `i/o timeout` issues in System Proxy mode alongside virtual/secondary network adapters.

## Assets Included
- **Android (Universal):** `DivineVpn-universal-release.apk`
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
