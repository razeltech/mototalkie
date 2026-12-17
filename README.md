# MotoTalkie — Tactical Radio Intercom (PWA)

Offline-first, peer-to-peer WebRTC motorcycle and group voice intercom built as an installable Progressive Web App (PWA) with a zero-dependency local LAN/Hotspot signaling server.

**Live Web App (GitHub Pages):** https://razeltech.github.io/mototalkie/

**GitHub Description:** Offline-first P2P WebRTC motorcycle & group radio intercom PWA with local Wi-Fi/hotspot relay, camera QR pairing, and real-time voice DSP filters.

**Repository Branches:**
- `main`: Pure Progressive Web App (PWA) hosted via GitHub Pages for iOS, iPadOS, Android, and desktop browsers with no app-store install required.
- `cross-platform`: Native Android / Windows cross-platform companion architecture and native service wrappers.

---

## Key Features

### Hybrid Signaling & Zero-Internet Operation
MotoTalkie automatically selects the best available signaling path without locking you into a single network mode:
- **Local Wi-Fi / Hotspot LAN WebSocket (`server.js`)**: Zero-dependency Node.js HTTP/HTTPS + RFC 6455 WebSocket hub for group rides over a phone hotspot or local router with no internet access.
- **Offline Camera QR & Manual Key Pair**: Direct WebRTC SDP exchange via `QRCode`, `BarcodeDetector` / `jsQR`, and gzip-compressed `BTZ1:` tokens over `RTCPeerConnection` DataChannels — works with zero internet and no server.
- **PeerJS Cloud Broker (`vendor/peerjs.min.js`)**: Automatic 4-digit channel discovery and STUN/WebRTC signaling when internet connectivity is available.
- **Same-Device Local Bus**: `BroadcastChannel` + `localStorage` fallback for multi-tab local testing.

### 5-Tab Portrait Console
- **Talk (`RADIO`)**: Start or join a group via nearby discovery, 4-digit group code, or QR scan; monitor live backlit LCD telemetry (group code, rider count, RTT, TX/RX meters, and inline Friends speaking indicator); toggle microphone mute from the top bar or circular Push-To-Talk (`Always on` / `Hold to talk`).
- **Riders (`SQUAD`)**: Live squad roster with active-speaker highlight, voice target selector (`Everyone` or individual rider), one-tap DM jump, shareable join URL + QR drawer, and Host moderation (`MUTE`, `WARN`, and `KICK`).
- **Messages (`CHAT`)**: One-tap quick ride cards (`Pull over`, `Low fuel`, `Danger ahead`, `Wait for me`, `Slow down`, `All good`) alongside group and direct messaging, automatically scrolled to the latest message.
- **Alerts (`ALERTS`)**: Chronological notifications log with `Clear all`.
- **Settings (`SETUP`)**: Saved rider name, hardware mic/speaker routing (`Find devices` / `setSinkId`), real-time Web Audio voice effects & noise cancellation, and Day/Night LCD mode toggle (Day mode by default).

### Real-Time Voice Effects & Noise Cancellation
- **Presets**: `Off` (Bypass), `Walkie-talkie` (RF bandpass + static + squelch), `Phone` (narrowband field phone), `Military` (combat net modulation + crypto chirps), `Clear voice` (speech-focused Voice Noise Cancellation), and `Cut wind noise` (highway helmet wind cut + noise gate).
- **Audio Guards**: Automatic RX ducking (`Stop echo`) and voice boost (`Voice boost`) without dropping active calls.

---

## Architecture Overview

```mermaid
flowchart LR
  RiderA["Rider A (PWA)"] -->|"WebRTC Opus Audio + DataChannel"| RiderB["Rider B (PWA)"]
  RiderA <-->|"Signaling: LAN WS / PeerJS / QR"| Hub["Signaling Bus (server.js or PeerJS)"]
  Hub <-->|"Signaling: LAN WS / PeerJS / QR"| RiderB
```

---

## Quick Start

### 1. Instant Web App (GitHub Pages PWA)
Open **https://razeltech.github.io/mototalkie/** on iPhone/iPad (Safari -> Share -> Add to Home Screen), Android Chrome (Install App), or desktop browsers. After the first load, `sw.js` caches all assets locally for offline operation.

### 2. Local Wi-Fi / Hotspot LAN Server (Recommended for Offline Group Rides)
Requires **Node.js** (zero external dependencies):

```bash
node server.js
```

By default the server listens on port `8080` (override with `PORT=3000 node server.js`) and prints both `localhost` and local Wi-Fi IPv4 URLs.

> [!IMPORTANT]
> Mobile browsers require a secure origin (`HTTPS` or `localhost`) to access the microphone and camera (`getUserMedia`).
> Place `key.pem` and `cert.pem` next to `server.js` to launch in **HTTPS + WSS** mode (`key.pem` / `cert.pem` are ignored by `.gitignore`), or test locally on `http://localhost:8080`.

### 3. Direct Offline QR / Key Pairing (No Server, No Internet)
1. **Leader** taps **Start a group** and opens **Show code** -> **Connect without internet** in the **Riders** tab.
2. **Rider** taps **Join a group** -> **Connect without internet** -> **1. Show my code**, and lets the Leader scan it (**1. Scan rider's code**).
3. **Rider** scans the Leader's reply QR (**2. Scan leader's code**) — or exchanges the invite/reply key via **Camera not working?** — to establish a direct offline WebRTC audio + chat link.

---

## Project Structure (`main` Branch)

| File | Purpose |
| :--- | :--- |
| `index.html` | Single-file PWA UI, WebRTC mesh engine, Web Audio DSP pipeline, QR pairing, and signaling client |
| `server.js` | Zero-dependency HTTP/HTTPS static file server and RFC 6455 WebSocket signaling relay |
| `sw.js` | Service worker (`mototalkie-pwa-v16`) with network-first + 3s timeout cache fallback |
| `manifest.webmanifest` | Standalone portrait PWA manifest and Day-theme metadata |
| `robots.txt`, `sitemap.xml` | Search engine crawl rules and sitemap for GitHub Pages |
| `icon.svg`, `icon-*.png` | Vector icon and iOS/Android PNG icons (`180`, `192`, `512`) |
| `vendor/peerjs.min.js` | Bundled PeerJS library for offline-capable loading |
| `vendor/qrcode.min.js` | Bundled QR code generator |
| `vendor/jsQR.min.js` | Bundled QR code decoder fallback when `BarcodeDetector` is unavailable |
| `.gitignore` | Excludes TLS certificates (`*.pem`), `node_modules/`, and OS metadata files |

---

## Server Security & Protocol Notes
- `server.js` validates static file paths with `path.relative` to prevent directory traversal outside the project root and returns `400` on malformed URLs and `403` on forbidden paths.
- WebSocket frames are capped at 1 MB (`1048576` bytes), and Ping frames (`0x9`) echo their payload in Pong responses (`0xA`) per RFC 6455.
