# DivineVpn v1.2.1

### Windows Installer, Auto-Updater & Release Packaging Fixes

- **Fixed Windows Installer (`DivineVpn-Setup-win-x64.exe`)**
  - Added `PrivilegesRequiredOverridesAllowed=dialog` so standard (non-admin) users can install per-user into `%LocalAppData%\Programs\DivineVpn` cleanly instead of failing UAC/admin checks.
  - Guarded Windows Firewall setup in `[Run]` with `Check: IsAdminInstallMode` so per-user installs never fail on `netsh`.
  - Added `shellexec` flag to post-install launch (`{app}\DivineVpn.exe`) so Inno Setup launches the elevated `requireAdministrator` app cleanly without `CreateProcess` Error 740.

- **Fixed In-App Auto-Updater on Windows**
  - Smart asset matching: installed builds (`unins000.exe` present) auto-update via `DivineVpn-Setup-win-x64.exe` with `/DIR="{cleanTarget}"` and automatically relaunch `DivineVpn.exe` after `/VERYSILENT` completion.
  - Portable builds continue updating cleanly via `DivineVpn-win-x64.zip`.

- **Restored Portable Windows Build Alongside Installer**
  - Release workflow now publishes both `DivineVpn-Setup-win-x64.exe` (installer) and `DivineVpn-win-x64.zip` (portable), alongside Linux (`DivineVpn-linux-x64.tar.gz`) and Android APKs.
