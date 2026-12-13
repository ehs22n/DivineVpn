# DivineVpn v1.4.0

### Plaintext Configs, Reliable Server Selection, Desktop Connectivity & Multi-ISP Speed

- **Removed `divine://` Config Encryption (`DivineCodec`) Across All Platforms**
  - Removed `DivineCodec` and `X-Divine-Client` headers from Android, Windows, and Linux clients.
  - Added cross-platform `ShareLinkSerializer` sanitization so legacy stored `divine://` links always export/copy as standard plaintext URIs (`vless://`, `vmess://`, `trojan://`, `hy2://`, `tuic://`).
  - Preserved native `xhttp` / `splithttp` transport parsing across both Desktop and Android.

- **Server Selection Lock & Real-Time `Overview` Sync**
  - Replaced silent `sing-box` `urltest` hijacking with `selector` so your chosen server stays locked until an actual failure triggers failover.
  - Selecting a server immediately updates `Overview`, reconnects across `CONNECTED` / `CONNECTING` / `RECONNECTING` states, and syncs live background failover back to the UI.
  - Preserved selected server across subscription refreshes by matching `(name, server, port, protocol)` and prevented crashes/bricks when selecting Xray-unsupported protocols (auto-switching cleanly to `sing-box`).

- **Desktop Connectivity & Reliability Overhaul (Windows & Linux)**
  - Fixed Desktop TUN routing loop by exempting `DivineVpn.exe` / `DivineVpn` (`process_name -> direct`).
  - Fixed Iranian ISP DNS poisoning in `XrayConfigGenerator` (`domainStrategy: "AsIs"` on both Desktop and Android) and fixed `AnyTls` `domain_resolver` (`dns-hosts`).
  - Fixed Avalonia `ToggleSwitch` bypass rule handlers, `*.ir` System Proxy bypass in `Global` mode, Watchdog re-entrancy & Xray Clash-API stalls, and post-connect probe race conditions.
  - Added live tunnel reload on key settings changes and full `xray` cleanup/packaging parity across `DivineVpn.iss` and `build-linux.{ps1,sh}`.

- **Multi-ISP Speed & DPI Bypass Controls**
  - Disabled always-on `tcp_fast_open` and `tls.fragment` by default for 2x-3x faster handshakes.
  - Added an optional **`TLS Fragment (DPI Bypass)`** toggle in Settings across Android, Windows, and Linux for restricted networks.
  - Added [docs/VPN_CONFIG_GUIDE.md](docs/VPN_CONFIG_GUIDE.md) documenting reproducible `3X-UI` inbound configurations and multi-ISP tuning.
