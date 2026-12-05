# cipherVPN — Cross-Platform VPN Client (Windows • Linux • Android)

cipherVPN is a high-resilience cross-platform VPN & proxy client built on **`sing-box` v1.14.7** with strict **Logic / UI separation**, **SQLite local persistence (`ciphervpn.db`)**, a **branded Splash Screen** with **GitHub Releases update detection**, **Multi-Network Auto-Recovery & Failover Watchdog**, and **Domain / Subdomain / Per-App Bypass Rules**.

## Supported Protocols & Formats
- **VLESS** (XTLS-Reality, `xtls-rprx-vision`, WebSocket, gRPC with `permit_without_stream`, HTTPUpgrade, HTTP/H2, uTLS Fingerprint)
- **VMess** (v2rayN Base64 JSON & URI, WebSocket, gRPC, TLS)
- **Trojan** (TCP, WS, gRPC, TLS, Reality)
- **Hysteria2** (`hy2://` / `hysteria2://`, `obfs=salamander`, `up/down mbps`)
- **TUIC v5** (`tuic://`, `bbr`, `native` UDP relay, `10s` heartbeat)
- **Shadowsocks** (`ss://` SIP002, Legacy, 2022 AEAD)
- **WireGuard** (`wg://` / `wireguard://` and `[Interface]/[Peer]` `.conf` files)
- **SOCKS5 / HTTP / HTTPS**
- **Subscriptions** (Base64, Clash/Mihomo YAML, sing-box / Xray JSON with quota parsing)

## Startup, SQLite & Auto-Update Flow
1. **Splash Screen:** Launches immediately on startup while initializing SQLite (`ciphervpn.db`), loading servers, subscriptions, bypass rules, and settings off the UI thread.
2. **GitHub Update Check:** Queries `https://api.github.com/repos/ehs22n/CipherVpn/releases/latest` on startup (with a short non-blocking timeout) and from Settings; if a newer version tag exists, presents an in-app update prompt linking directly to the matching platform release asset.

## CI/CD Workflows
- [CI Workflow](.github/workflows/ci.yml): Runs .NET tests, `sing-box check` schema validation, and Android compilation on every push/PR to `main`.
- [Release Workflow](.github/workflows/release.yml): Triggered automatically on version tags (e.g., `git tag v1.0.0 && git push origin v1.0.0`) to build Windows (`cipherVPN-win-x64.zip`), Linux (`cipherVPN-linux-x64.tar.gz`), and Android APKs (`cipherVPN-android-*.apk`) and publish a GitHub Release.

## Local Build & Test Commands
```powershell
# 1. Fetch sing-box & hev-socks5-tunnel core binaries
.\scripts\fetch-cores.ps1 -Target all

# 2. Run unit tests & sing-box config schema validation
dotnet test desktop\CipherVPN.sln -c Release

# 3. Build self-contained Windows, Linux, and Android packages
.\scripts\build-windows.ps1
.\scripts\build-linux.ps1
.\scripts\build-android.ps1
```
