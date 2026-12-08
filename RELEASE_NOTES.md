# DivineVpn v1.2.0

### Packaging, Installer & Zero-Nagging-Prompt Release

- **Embedded `sing-box` Core (No Separate `core/` Folder)**
  - Bundled `sing-box.exe` (Windows) and `sing-box` (Linux) directly inside the `DivineVpn` executable as an embedded resource.
  - On startup, DivineVpn extracts the verified binary (SHA-256 cached) into `%LocalAppData%\DivineVpn\core\`, strips any `:Zone.Identifier` SmartScreen mark-of-the-web flag, and skips redundant disk writes across runs.

- **Single Elevation & Automatic Windows Firewall Rules**
  - Added `requireAdministrator` to `app.manifest` so DivineVpn prompts once at launch when needed instead of spawning repeated UAC prompts on every `sing-box.exe` connect/reconnect/stop cycle.
  - Automatically registers Windows Firewall inbound/outbound allow rules for `"DivineVpn sing-box Core"` (and `"DivineVpn App"` during installation) so Windows Defender Firewall stops prompting when starting TUN.

- **Real Windows Installer (`DivineVpn-Setup-win-x64.exe`)**
  - Replaced the portable Windows zip archive with a full Inno Setup installer (`DivineVpn-Setup-win-x64.exe`) that installs into `Program Files\DivineVpn`, registers Start Menu & Desktop shortcuts, sets up Windows Firewall rules, and cleans up rules and extracted core files on uninstall.
  - Updated Desktop in-app updater (`UpdateCheckService`) to download and silently run `DivineVpn-Setup-win-x64.exe` (with `.zip` fallback for older releases).
