# DivineVpn v1.1.7

## What's New
- **Cross-Platform Kill Switch (Off by Default, Saved in SQLite):**
  - **Android:** Keeps the active TUN interface locked on unexpected tunnel drop/restart until you explicitly tap **Disconnect**, preventing IP leaks (plus shortcut to OS Always-On VPN & Block mode).
  - **Windows & Linux Desktop:** Locks System Proxy (`127.0.0.1:<port>`) in Proxy mode and applies OS firewall rules (`netsh advfirewall` / `iptables`) in elevated TUN mode if the tunnel drops unexpectedly until **Disconnect**.
- **Expanded Native `sing-box 1.14.7` Protocols (Android, Windows & Linux):**
  - Added **OpenConnect** (`openconnect://` / `anyconnect://`), **SSH Tunnel** (`ssh://`), **AnyTLS** (`anytls://`), **ShadowTLS** (`shadowtls://`), and **Tailscale** (`tailscale://`) alongside **WireGuard**, **VLESS** (+ Reality), **VMess**, **Trojan**, **Shadowsocks**, **Hysteria2**, **TUIC**, **SOCKS5**, and **HTTP**.
  - Full QR Code sharing/scanning and `sing-box` schema validation support across all platforms.

## Assets Included
- **Android (Universal):** `DivineVpn-universal-release.apk`
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
