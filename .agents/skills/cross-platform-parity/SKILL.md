---
name: cross-platform-parity
description: >-
  Enforces cross-platform implementation parity across all DivineVpn targets
  (Android, Windows, and Linux Desktop). Activate on EVERY feature request,
  UI update, settings change, bug fix, or branding/workflow task unless the
  user explicitly restricts the request to a single platform. Requires asking
  the user for explicit permission before proceeding if a task cannot be
  implemented on one of the platforms.
---

# Cross-Platform Parity & Permission Gate

DivineVpn is a multi-platform repository supporting **all** of the following targets:

1. **Mobile (Android):** `android/` (Kotlin + Jetpack Compose + `DivineVpnService`)
2. **Desktop (Windows & Linux):** `desktop/DivineVpn.Core/`, `desktop/DivineVpn.Desktop/`, `desktop/DivineVpn.Tests/` (C# / .NET 10 + Avalonia)
3. **Build & Release Automation:** `scripts/` and `.github/workflows/` (when packaging, icons, assets, or versioning are affected)

---

## Mandatory Rules

### 1. Implement Every Task Across All Platforms
- Unless the user **explicitly** restricts a request to a single platform (e.g., *"only on Android"* or *"just for Windows"*), treat every feature, setting, bug fix, UI improvement, or branding change as a **cross-platform requirement**.
- Keep feature behavior, SQLite persistence, config parsing, UI labels (pure English UI), and visual polish consistent across **Android**, **Windows**, and **Linux**.

### 2. Feasibility Check & Mandatory Permission Gate
Before implementing a task, evaluate whether it can be implemented cleanly on **every** platform (Android, Windows, Linux):
- If the task **is feasible on all platforms**: implement it on all platforms.
- If the task **is NOT possible or is blocked on one or more platforms** (due to OS sandbox limits, missing hardware/API support, privilege requirements, or platform architecture):
  1. **Stop before editing code** (or before skipping the blocked platform).
  2. Clearly inform the user:
     - Which platform(s) **can** support the feature.
     - Which platform(s) **cannot** support it, and the exact technical reason.
  3. **Ask the user for explicit permission** on whether to proceed with the remaining supported platform(s) only, use an alternative/fallback on the limited platform, or cancel.
  4. **Never** silently omit a platform without asking first.

### 3. Cross-Platform Verification
Before finishing any task:
- Run Desktop tests (`dotnet test desktop/DivineVpn.sln -c Release`) and relevant Desktop builds (`scripts/build-windows.ps1`, `scripts/build-linux.ps1`) when Desktop code or assets change.
- Run Android unit tests (`gradlew testDebugUnitTest`) and/or release packaging (`scripts/build-android.ps1`) when Android code, manifest, or resources change.
- Report exact per-platform status (Android, Windows, Linux) in the final response.
