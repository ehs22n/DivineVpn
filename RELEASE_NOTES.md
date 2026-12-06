# DivineVpn v1.1.1

## Highlights — Maximum Connection Stability & ISP DPI Bypass
- **Instant Pre-Resolved Server DNS (`dns-hosts` + Physical Adapter Detection):** Resolves domain-based VLESS/VMess/Trojan servers via the OS/physical network resolver before launching `sing-box`, eliminating `context deadline exceeded` timeouts on Android (where `/etc/resolv.conf` is absent) and multi-adapter Windows systems.
- **Native TLS Fragmentation for Direct TLS / Vision Nodes:** Enables `fragment` + `fragment_fallback_delay` on TCP TLS outbounds (`xtls-rprx-vision`, WebSocket/HTTPUpgrade TLS) to bypass SNI inspection and connection resets on restricted networks.
- **Fast Encrypted Tunnel DNS (`TCP` / `HTTPS`) & Smarter Multi-Node `urltest` Pool:**
  - Expanded failover pool up to **15** diverse nodes grouped by both protocol and port (`VLESS-REALITY`, `VLESS`, `Trojan`, etc.).
  - Faster health probes (`15s` interval, `80ms` tolerance) and immediate full-scan failover to the fastest reachable server if the selected node stalls on startup.
  - Automatic Windows TUN-to-System-Proxy fallback and dynamic port binding if default local ports are occupied.

## Assets Included
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
- **Android APKs:** `DivineVpn-arm64-v8a-debug.apk`, `DivineVpn-armeabi-v7a-debug.apk`, `DivineVpn-x86_64-debug.apk`
