# DivineVpn v1.3.0

### Dual-Engine Architecture: `sing-box` + `Xray-core` Across All Platforms

- **Added `Xray-core` (`v26.11.9`) & Engine Switcher (Windows, Linux, Android)**
  - Switch between **`sing-box` (`v1.14.7`)** and **`Xray-core` (`v26.11.9`)** directly from Settings on Desktop and Android.
  - Bundled `xray.exe` (Windows), `xray` (Linux), and `libxray.so` (`arm64-v8a` & `x86_64` Android) alongside `sing-box`.
  - Added native `XrayConfigGenerator` on both Desktop (`C#`) and Android (`Kotlin`) supporting `VLESS` (`Reality`, `TLS`, `spiderX`, `flow`), `VMess`, `Trojan`, `Shadowsocks`, `WireGuard`, `WS`, `HTTPUpgrade`, `XHTTP`, `gRPC`, and `BypassDomains` / `BypassIran` rules without external `geoip.dat` / `geosite.dat` dependencies.
  - Added proxy-level tunnel delay probing and watchdog health checks for Xray mode across Desktop (HTTP proxy probe) and Android (SOCKS5 proxy probe via `hev-socks5-tunnel`).
  - Automatic Windows Defender Firewall rules (`"DivineVpn xray Core"`) when extracting `xray.exe`.
