# MotoTalkie — Multi-Channel & Cross-Platform Development Plan

## 1. Objective & Device Matrix

Target environment:
- **Apple:** iPhone (iOS), iPad (iPadOS)
- **Android:** 2x Android phones
- **Desktop:** Windows PC, Windows Laptop

Core requirements that motivate moving beyond a browser PWA:
1. **True Zero-Internet Discovery:** Devices connect and discover each other directly on a phone hotspot or local Wi-Fi without needing a laptop running `server.js` or initial internet access.
2. **Background & Locked-Screen Intercom:** Voice transmission/reception continues when the screen is locked or the phone is in a pocket/helmet mount.
3. **Direct Calling & Offline Alerts:** Incoming ride calls and emergency/hazard alerts ring and trigger local notifications even when the app is backgrounded.
4. **Zero-Friction LAN Permissions:** No self-signed HTTPS certificates (`cert.pem`/`key.pem`) required to unlock microphone or camera on local IP addresses.

---

## 2. Proper Multi-Channel Architecture

Instead of hardcoded demo labels, a production channel system separates **Channel Identity**, **Access Scope**, and **Transport Room Routing**.

### 2.1 Channel Model
```json
{
  "id": "ch_ridesquad_4821",
  "scope": "public",
  "name": "#RideSquad",
  "code": "4821",
  "passcodeHash": null,
  "hostPeerId": "BT-8F2K1-9A",
  "maxRiders": 8,
  "createdAt": 1797419000000
}
```

- **Public Channels (`scope: "public"`):**
  - Broadcast over local mDNS/UDP beacons so any nearby rider running MotoTalkie sees the channel in the Channel Deck (`^` / `v` or list) and can join with one tap.
  - Backlit **Green** LCD state in UI.
- **Private Channels (`scope: "private"`):**
  - Protected by either a 4-digit PIN/passcode (`passcodeHash` verified via challenge-response during `JOIN_REQUEST`) or a QR invite token containing an ephemeral symmetric room key.
  - Only advertised as a locked channel (or hidden until scanned/entered by code).
  - Backlit **Amber** LCD state in UI.

### 2.2 Channel Lifecycle & Switching Rules
1. **Discovery Registry:** Store discovered LAN channels in a TTL map (`lastSeen` timeout ~5s) separate from saved favorite channels (`localStorage` / SQLite).
2. **Graceful Channel Switch:** Switching channels (`^` / `v`, dropdown, or `+` create) while already connected triggers an in-app confirmation modal, sends `HANGUP` cleanly on the current mesh, tears down `RTCPeerConnection` / `AudioTrack`s, and joins/hosts the new channel without leaking audio nodes.
3. **Host Migration / Fallback:** If the Host leaves a Public channel, optionally elect the longest-connected peer as the new Host (deterministic lowest `peerId` or join timestamp) so group rides do not drop when one rider stops.

---

## 3. Cross-Platform Stack Comparison & Selection

| Criteria | Flutter (Recommended) | React Native / Expo | Capacitor + Electron |
| :--- | :--- | :--- | :--- |
| **Targets from 1 Codebase** | iOS, iPadOS, Android, Windows | iOS, iPadOS, Android (+ Electron separate) | iOS, iPadOS, Android (+ Electron separate) |
| **WebRTC Voice Mesh** | `flutter_webrtc` | `react-native-webrtc` | Browser WebRTC + native audio session |
| **Zero-Internet Discovery** | `bonsoir` (mDNS) + `RawDatagramSocket` (UDP) | `react-native-zeroconf` + `react-native-udp` | Custom Swift/Kotlin Capacitor plugin |
| **Background Audio & Calling** | `flutter_callkit_incoming` + `audio_session` | `react-native-callkeep` + `InCallManager` | Native `CallKit` / `ConnectionService` plugin |
| **Windows PC Build** | Native Windows `.exe` built directly on Windows | Requires separate Electron/Web wrapper | Requires Electron wrapper |
| **iOS Build from Windows** | Cloud macOS (Codemagic / GitHub Actions) | Expo EAS Build / GitHub Actions | Cloud macOS (GitHub Actions / Appflow) |

**Recommended Choice:** **Flutter** (single codebase for iPhone, iPad, Android, and Windows) — or **Capacitor** if maximum reuse of the existing HTML/JS WebRTC + DSP engine is preferred for v1.

---

## 4. Building & Installing on iOS from a Windows PC

Because Xcode requires macOS to compile `.ipa` binaries, use a **Windows-first + Cloud Mac CI** workflow:

1. **Develop & Test on Windows + Android locally:** Write all shared UI, channel logic, and WebRTC/UDP discovery on Windows and deploy directly via USB/Wi-Fi to your Windows PC, laptop, and 2 Android phones.
2. **Build `.ipa` in the Cloud:** Push to GitHub and trigger a **GitHub Actions (`macos-latest`)** or **Codemagic** workflow to compile the signed or unsigned `.ipa`.
3. **Install onto iPhone & iPad from Windows:**
   - **Free Apple ID:** Download the `.ipa` artifact on Windows and sideload via **Sideloadly** or **AltServer (AltStore)** over USB/Wi-Fi (up to 3 apps, re-signed every 7 days).
   - **Apple Developer Program (\$99/yr):** Upload directly from CI to **TestFlight** (90-day builds, wireless install on iPhone & iPad) or sign **Ad Hoc** builds (1-year validity using your device UDIDs).

---

## 5. Offline Calling, Alerts & Background Execution

### iOS & iPadOS
- Enable `UIBackgroundModes`: `audio`, `voip` (for CallKit audio routing).
- Configure `AVAudioSession` with category `.playAndRecord`, mode `.voiceChat`, and options `[.allowBluetooth, .allowBluetoothA2DP, .defaultToSpeaker]` for helmet intercom headsets.
- Use **CallKit** for direct rider-to-rider ring requests received over the local LAN socket/UDP channel when the app is awake/backgrounded, plus `UNUserNotificationCenter` local notifications for tactical quick cards (`HAZARD`, `PULL OVER`, `FUEL LOW`).

### Android
- Run an active `ForegroundService` (`foregroundServiceType="microphone|mediaPlayback"`) with a persistent ongoing ride notification so Android Doze mode does not kill WebRTC or local discovery sockets when the screen turns off.
- Request `IGNORE_BATTERY_OPTIMIZATIONS` prompt during ride setup for long trips.
- Use high-priority local Notification Channels for direct call rings and host `WARN` alerts.

### Windows PC & Laptop
- Can act either as an equal rider node or as an optional **Base Station / Dispatch Console** (displaying all active LAN channels, squad telemetry, and voice dispatch).

---

## 6. Phased Implementation Roadmap

### Phase 1 — Shared Protocol & Channel Registry
- Standardize JSON signaling schema (`HOST_BEACON`, `JOIN_REQUEST`, `OFFER`, `ANSWER`, `ICE_CANDIDATE`, `ROSTER_SYNC`, `CALL_RING`, `CALL_ACCEPT`, `CALL_DECLINE`, `ALERT_EVENT`) across LAN UDP/WebSocket and WebRTC DataChannels.
- Add Private channel PIN verification and deterministic channel code mapping.

### Phase 2 — Native Discovery & Background Audio Foundation
- Implement mDNS (`_mototalkie._tcp.local`) + UDP subnet broadcast discovery so zero-internet hotspots require no server laptop.
- Wire iOS `AVAudioSession` + Android `ForegroundService` + Bluetooth HFP/SCO helmet mic routing.

### Phase 3 — Direct Calling & Offline Notifications
- Implement `CALL_RING` / `CALL_ACCEPT` / `CALL_DECLINE` signaling over LAN/DataChannel.
- Integrate CallKit (iOS), ConnectionService/Full-Screen Intent (Android), and local notifications across all platforms.

### Phase 4 — Hardware Channel Deck UI & Multi-Channel Polish
- Port the backlit LCD (`Public` Green / `Private` Amber), hardware `+` / `^` / `v` / `Power` channel switcher, circular PTT hold button, and collapsible settings cards into the cross-platform app.
- Set up automated GitHub Actions builds outputting Windows `.exe`, Android `.apk`, and iOS `.ipa` artifacts.
