# DivineVpn v1.1.3

## What's Fixed
- **Fixed Android QR Code Camera Scanner Crash/Failure:**
  - Replaced the nested `Dialog` camera host (which caused `ContextThemeWrapper cannot be cast to LifecycleOwner` / `SurfaceView` preview failures on Android) with a full-screen overlay bound directly to the unwrapped `LifecycleOwner`.
  - Switched `PreviewView` to `ImplementationMode.COMPATIBLE`, added `ResolutionSelector` (`1280x720`), proper `ProcessCameraProvider.unbindAll()` cleanup on close/reopen, back-to-front camera fallback, and a manual **Flip** camera toggle alongside **Flash** and **Pick Image**.
- **Consistent Signing & Backup/Restore (carried from v1.1.2+):**
  - Signed with the permanent repository release keystore so updates after `v1.1.2+` install directly in place without erasing SQLite settings or servers.

## Assets Included
- **Windows (x64):** `DivineVpn-win-x64.zip`
- **Linux (x64):** `DivineVpn-linux-x64.tar.gz`
- **Android APKs:** `DivineVpn-arm64-v8a-release.apk`, `DivineVpn-armeabi-v7a-release.apk`, `DivineVpn-x86_64-release.apk`
