# Android Build Guide

## Prerequisites
- Node.js 20+
- Android Studio / Android SDK + JDK 17+

## Build Locally

```bash
cd android
npm install
npm run setup
npx cap open android
```

`npm run setup` automatically:
1. Syncs the latest PWA web bundle from `main` into `android/www/`.
2. Generates the Capacitor Android project (`android/android/`).
3. Copies `MainActivity.java`, `RidePlugin.java`, `RideService.java`, and `Hub.java` into `com.razeltech.mototalkie`.
4. Patches `AndroidManifest.xml` with microphone, camera, Wi-Fi multicast, wake-lock, notification permissions, cleartext LAN WebSocket support, and the `RideService` foreground service.

## Offline Hotspot Test
1. **Phone A:** Turn on the mobile hotspot (internet off), open MotoTalkie, tap **Start**.
2. **Phone B:** Connect to Phone A's hotspot, open MotoTalkie, tap **Join** (auto-discovers Phone A over UDP port `8766`), enter the 4-digit code, and tap **Join**.
3. Lock both screens and verify background audio continues via `RideService`.
