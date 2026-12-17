# MotoTalkie — Cross-Platform Native Apps (Windows & Android)

This branch (`cross-platform`) is cleanly segregated from `main` (which hosts the pure GitHub Pages PWA at https://razeltech.github.io/mototalkie/).

Native wrappers share the exact UI, WebRTC mesh, and Web Audio DSP engine from `main` via `scripts/sync-pwa.ps1` (Windows) and `scripts/sync-pwa.sh` (macOS/Linux), adding native **zero-internet UDP beacon discovery (`8766`)**, an **embedded RFC 6455 WebSocket hub (`8765`)**, and **background/wake-lock execution**.

---

## Folder Structure

| Path | Platform / Purpose |
| :--- | :--- |
| `windows/` | Native Windows `.NET 9` (`net9.0-windows`) WebView2 host (`MainForm.cs`), C# WebSocket relay (`HubServer.cs`), UDP discovery (`BeaconDiscovery.cs`), and `window.__ride` COM bridge (`RideBridge.cs`) |
| `android/` | Capacitor Android wrapper + native Java `RidePlugin.java`, `Hub.java`, `RideService.java` (foreground microphone service), and `AndroidManifest.xml` auto-configurator |
| `scripts/` | `sync-pwa.ps1` / `sync-pwa.sh` — pulls latest PWA assets from `main` into `windows/wwwroot/` and `android/www/` without duplicating web source in this branch |
| `.github/workflows/` | GitHub Actions CI building `mototalkie-windows-x64` and `mototalkie-android-debug-apk` artifacts |
| `CROSS_PLATFORM_PLAN.md` | Full multi-platform roadmap (iOS/iPadOS CallKit, Android ForegroundService, Windows Base Station) |

---

## Quick Start: Windows Desktop (`.NET 9`)

Requires **.NET 9 SDK** and **Microsoft Edge WebView2 Runtime** (preinstalled on Windows 10/11).

```powershell
# 1. Pull latest PWA bundle from main
.\scripts\sync-pwa.ps1

# 2. Build and run
dotnet run --project .\windows\MotoTalkie.csproj
```

Publish a standalone release folder:

```powershell
dotnet publish .\windows\MotoTalkie.csproj -c Release -r win-x64 --self-contained false -o .\publish\windows-x64
```

---

## Quick Start: Android (Capacitor + Native Service)

See [android/BUILD.md](./android/BUILD.md) for local Android Studio / CLI build instructions.
