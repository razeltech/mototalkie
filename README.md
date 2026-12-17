# MotoTalkie — Tactical Radio Intercom

Offline-first, peer-to-peer WebRTC motorcycle and group voice intercom built as an installable Progressive Web App (PWA) with a zero-dependency local LAN/Hotspot signaling server.

---

## Promo Video

<video src="./promo/MotoTalkie_Promo_Landscape_16x9.mp4" controls width="100%"></video>

- **Landscape (16:9 — LinkedIn & Facebook):** [MotoTalkie_Promo_Landscape_16x9.mp4](./promo/MotoTalkie_Promo_Landscape_16x9.mp4) (`1920x1080`, `26s`)
- **Portrait (9:16 — Instagram Reels, WhatsApp Status & Facebook Reels):** [MotoTalkie_Promo_Portrait_9x16.mp4](./promo/MotoTalkie_Promo_Portrait_9x16.mp4) (`1080x1920`, `26s`)
- **Portrait Preview Variant:** [moto-talkie-promo-preview.mp4](./promo/moto-talkie-promo-preview.mp4) (`1080x1920`, `26s`)

**Description:** MotoTalkie turns the phones riders already carry into an offline tactical walkie-talkie for highways, hills, and remote trails — combining local Wi-Fi/hotspot relays, direct camera QR handshakes, Day/Night backlit LCDs, wind-cut voice DSP, one-tap group alerts, and a locked-hold circular Push-To-Talk button across iPhone, iPad, Android, and desktop.

**Tags:** `moto-talkie` `motorcycle-intercom` `offline-walkie-talkie` `webrtc` `p2p-voice` `pwa` `group-riding` `local-wifi` `qr-pairing` `dsp-audio`

---

## Key Features

### Hybrid Signaling & Zero-Internet Operation
MotoTalkie automatically selects the best available signaling path without locking you into a single network mode:
- **Local Wi-Fi / Hotspot LAN WebSocket (`server.js`)**: Zero-dependency Node.js HTTP/HTTPS + RFC 6455 WebSocket hub for group rides over a phone hotspot or local router with no internet access.
- **Offline Camera QR & Manual Key Pair**: Direct WebRTC SDP exchange via `QRCode`, `BarcodeDetector` / `jsQR`, and gzip-compressed `BTZ1:` tokens over `RTCPeerConnection` DataChannels — works with zero internet and no server.
- **PeerJS Cloud Broker (`vendor/peerjs.min.js`)**: Automatic 4-digit channel discovery and STUN/WebRTC signaling when internet connectivity is available.
- **Same-Device Local Bus**: `BroadcastChannel` + `localStorage` fallback for multi-tab local testing.

### 5-Tab Tactical Console
- **RADIO**: Host or scan nearby channels, join via 4-digit channel code, monitor live LCD telemetry (channel code, node count, RTT, TX/RX audio meters), switch between `CONTINUOUS` and `PTT HOLD` transmit modes, and control transmission with a tactile PTT switch.
- **SQUAD**: Live squad roster, quick voice target selector (`ALL (GROUP)` or individual `@RIDER`), one-tap DM jump, shareable join URL + QR drawer, and Host moderation (`MUTE`, flashing `WARN` siren overlay, and `KICK`).
- **CHAT**: One-tap tactical quick cards (`PULL OVER`, `FUEL LOW`, `HAZARD`, `WAIT UP`, `SLOW DOWN`, `ALL GOOD`) alongside group and direct text messaging over WebRTC DataChannels and the signaling bus.
- **ALERTS**: Chronological notifications log with `CLEAR ALL`.
- **SETTINGS**: Collapsible sections for hardware mic/speaker routing (`SCAN HW` / `setSinkId`), real-time Web Audio **TX/RX Radio Effects & Voice Noise Cancellation**, and **5 Skins with Day & Night Modes** (Green backlit Night LCD / Amber backlit Day LCD).

### Real-Time TX/RX Radio Effects, Noise Cancellation & Themes
- **DSP Scope**: Apply effects and noise cancellation to **`TX VOICE`**, **`RX VOICE`**, or **`TX + RX`** simultaneously without dropping active calls.
- **DSP Presets**: `CLEAN` (Bypass), `WALKIE` (Walkie-Talkie RF bandpass + static + squelch), `TELEPHONY` (Tactical μ-law narrowband field phone), `DEFENCE` (Combat net modulation + crypto chirp tones + static), `VOICE NC` (Speech-focused Voice Noise Cancellation), and `WIND NC` (Highway helmet wind cut + noise gate).
- **Custom Controls**: High-Pass Wind Cut (`80–600 Hz`), Low-Pass Hiss Cut (`1800–8000 Hz`), Radio Static Noise (`0–40%` carrier-gated hiss & crackle), Noise Gate (`0–35%`), `VOICE NC` (hardware + cascaded rumble cut + presence EQ), `ECHO GUARD` (automatic RX ducking during TX), Dynamics Compressor (`COMP`), and Radio `SQUELCH` tail & Roger/defence chirps.
- **5 Dual-Mode Themes** (each with Day & Night palettes): `TACTICAL`, `MOTO GP`, `STEALTH`, `RETRO 80s`, and `MIL-SPEC OPS`.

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

### 1. Local Wi-Fi / Hotspot LAN Server (Recommended for Offline Group Rides)
Requires **Node.js** (no `npm install` needed — zero external dependencies):

```bash
node server.js
```

By default the server listens on port `8080` (override with `PORT=3000 node server.js`) and prints both `localhost` and local Wi-Fi IPv4 URLs.

> [!IMPORTANT]
> Mobile browsers require a secure origin (`HTTPS` or `localhost`) to access the microphone and camera (`getUserMedia`).
> Place `key.pem` and `cert.pem` next to `server.js` to automatically launch in **HTTPS + WSS** mode (`key.pem` / `cert.pem` are ignored by `.gitignore`), or test locally on `http://localhost:8080`.

### 2. Static / HTTPS Hosting (Online + Cached Offline PWA)
Serve the directory from any static HTTPS host (such as GitHub Pages). On first load, `sw.js` caches all local assets (`index.html`, `manifest.webmanifest`, `icon.svg`, `icon-180.png`, `icon-192.png`, `icon-512.png`, and `vendor/*`) for offline use.

### 3. Direct Offline QR / Key Pairing (No Server, No Internet)
1. **Host** taps `HOST TX` and opens the QR / Offline Pair drawer in the **SQUAD** tab.
2. **Rider** taps `SCAN RX`, opens `+ OFFLINE QR PAIR`, taps `1. SHOW MY QR`, and lets the Host scan it (`1. SCAN RIDER QR`).
3. **Rider** scans the Host's answer QR (`2. SCAN HOST QR`) — or exchanges the `BTZ1:` key via `MANUAL KEY FALLBACK` — to establish a direct offline WebRTC audio + chat link.

---

## Project Structure

| File | Purpose |
| :--- | :--- |
| `index.html` | Single-file PWA UI, WebRTC mesh engine, Web Audio DSP pipeline, QR pairing, and signaling client |
| `server.js` | Zero-dependency HTTP/HTTPS static file server and RFC 6455 WebSocket signaling relay |
| `sw.js` | Service worker (`mototalkie-pwa-v10`) with network-first + 3s timeout cache fallback |
| `manifest.webmanifest` | Standalone PWA manifest and theme metadata |
| `icon.svg`, `icon-*.png` | Vector icon and iOS/Android PNG icons (`180`, `192`, `512`) |
| `CROSS_PLATFORM_PLAN.md` | Multi-channel architecture and native iOS/Android/Windows development plan |
| `promo/` | Landscape (`16:9`) and Portrait (`9:16`) promotional MP4 videos |
| `vendor/peerjs.min.js` | Bundled PeerJS library for offline-capable loading |
| `vendor/qrcode.min.js` | Bundled QR code generator |
| `vendor/jsQR.min.js` | Bundled QR code decoder fallback when `BarcodeDetector` is unavailable |
| `.gitignore` | Excludes TLS certificates (`*.pem`), `node_modules/`, and OS metadata files |

---

## Server Security & Protocol Notes
- `server.js` validates static file paths with `path.relative` to prevent directory traversal outside the project root and returns `400` on malformed URLs and `403` on forbidden paths.
- WebSocket frames are capped at 1 MB (`1048576` bytes), and Ping frames (`0x9`) echo their payload in Pong responses (`0xA`) per RFC 6455.
