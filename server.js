// Zero-dependency Local Wi-Fi / Hotspot Offline Server & Signaling Hub for MotoTalkie
// Usage: node server.js (optional HTTPS if key.pem & cert.pem exist in this folder)
const http = require("http");
const https = require("https");
const fs = require("fs");
const path = require("path");
const os = require("os");
const crypto = require("crypto");

const PORT = Number(process.env.PORT || 8080);
const ROOT = __dirname;

const MIME = {
  ".html": "text/html; charset=utf-8",
  ".js": "application/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".svg": "image/svg+xml",
  ".webmanifest": "application/manifest+json; charset=utf-8",
  ".json": "application/json; charset=utf-8",
  ".png": "image/png"
};

function requestHandler(req, res) {
  let cleanUrl;
  try {
    cleanUrl = decodeURIComponent((req.url || "/").split("?")[0]);
  } catch (_) {
    res.writeHead(400);
    res.end("Bad Request");
    return;
  }
  const relPath = cleanUrl === "/" ? "index.html" : cleanUrl.replace(/^\/+/, "");
  const filePath = path.resolve(ROOT, relPath);
  const relFromRoot = path.relative(ROOT, filePath);

  if (relFromRoot.startsWith("..") || path.isAbsolute(relFromRoot)) {
    res.writeHead(403);
    res.end("Forbidden");
    return;
  }

  fs.readFile(filePath, (err, data) => {
    if (err) {
      res.writeHead(404);
      res.end("Not found");
      return;
    }
    const ext = path.extname(filePath).toLowerCase();
    res.writeHead(200, {
      "Content-Type": MIME[ext] || "application/octet-stream",
      "Cache-Control": "no-cache"
    });
    res.end(data);
  });
}

// Minimal RFC 6455 WebSocket Frame Parser / Encoder
const clients = new Map(); // socket -> { peerId, rideCode, role }

function encodeWsText(str) {
  const payload = Buffer.from(str, "utf8");
  const len = payload.length;
  let header;
  if (len < 126) {
    header = Buffer.from([0x81, len]);
  } else if (len < 65536) {
    header = Buffer.alloc(4);
    header[0] = 0x81;
    header[1] = 126;
    header.writeUInt16BE(len, 2);
  } else {
    header = Buffer.alloc(10);
    header[0] = 0x81;
    header[1] = 127;
    header.writeBigUInt64BE(BigInt(len), 2);
  }
  return Buffer.concat([header, payload]);
}

function sendWs(socket, obj) {
  if (socket.destroyed) return;
  try {
    socket.write(encodeWsText(JSON.stringify(obj)));
  } catch (_) {}
}

function attachWebSocketServer(server) {
  server.on("upgrade", (req, socket) => {
    const key = req.headers["sec-websocket-key"];
    if (!key) {
      socket.destroy();
      return;
    }
    const accept = crypto
      .createHash("sha1")
      .update(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")
      .digest("base64");

    socket.write(
      "HTTP/1.1 101 Switching Protocols\r\n" +
      "Upgrade: websocket\r\n" +
      "Connection: Upgrade\r\n" +
      `Sec-WebSocket-Accept: ${accept}\r\n\r\n`
    );

    clients.set(socket, { peerId: null, rideCode: null, role: null });
    let buffer = Buffer.alloc(0);

    socket.on("data", (chunk) => {
      buffer = Buffer.concat([buffer, chunk]);
      while (buffer.length >= 2) {
        const first = buffer[0];
        const second = buffer[1];
        const opcode = first & 0x0f;
        const masked = (second & 0x80) !== 0;
        let payloadLen = second & 0x7f;
        let offset = 2;

        if (payloadLen === 126) {
          if (buffer.length < 4) return;
          payloadLen = buffer.readUInt16BE(2);
          offset = 4;
        } else if (payloadLen === 127) {
          if (buffer.length < 10) return;
          const bigLen = buffer.readBigUInt64BE(2);
          if (bigLen > 1048576n) {
            socket.destroy();
            return;
          }
          payloadLen = Number(bigLen);
          offset = 10;
        }
        if (payloadLen > 1048576) {
          socket.destroy();
          return;
        }

        const maskLen = masked ? 4 : 0;
        if (buffer.length < offset + maskLen + payloadLen) return;

        const mask = masked ? buffer.subarray(offset, offset + 4) : null;
        const raw = Buffer.from(buffer.subarray(offset + maskLen, offset + maskLen + payloadLen));
        buffer = buffer.subarray(offset + maskLen + payloadLen);

        if (masked && mask) {
          for (let i = 0; i < raw.length; i++) raw[i] ^= mask[i % 4];
        }

        if (opcode === 0x8) {
          socket.end();
          return;
        }
        if (opcode === 0x9) {
          // Pong (echo ping payload per RFC 6455)
          const pongPayload = raw.subarray(0, 125);
          socket.write(Buffer.concat([Buffer.from([0x8a, pongPayload.length]), pongPayload]));
          continue;
        }
        if (opcode !== 0x1) continue;

        let msg;
        try {
          msg = JSON.parse(raw.toString("utf8"));
        } catch (_) {
          continue;
        }

        const meta = clients.get(socket);
        if (meta && msg.from) {
          meta.peerId = msg.from;
          if (msg.rideCode) meta.rideCode = msg.rideCode;
          if (msg.type === "HOST_BEACON") meta.role = "HOST";
        }

        // Route message to target peer or broadcast (for HOST_BEACON / JOIN_REQUEST)
        for (const [peerSocket, peerMeta] of clients.entries()) {
          if (peerSocket === socket) continue;
          if (msg.to) {
            if (peerMeta.peerId === msg.to || (peerMeta.role === "HOST" && `mototalkie-v3-host-${peerMeta.rideCode}` === msg.to)) {
              sendWs(peerSocket, msg);
            }
          } else {
            sendWs(peerSocket, msg);
          }
        }
      }
    });

    const cleanup = () => clients.delete(socket);
    socket.on("close", cleanup);
    socket.on("error", cleanup);
  });
}

const keyPath = path.join(ROOT, "key.pem");
const certPath = path.join(ROOT, "cert.pem");
const useHttps = fs.existsSync(keyPath) && fs.existsSync(certPath);

const server = useHttps
  ? https.createServer({ key: fs.readFileSync(keyPath), cert: fs.readFileSync(certPath) }, requestHandler)
  : http.createServer(requestHandler);

attachWebSocketServer(server);

server.listen(PORT, "0.0.0.0", () => {
  const proto = useHttps ? "https" : "http";
  console.log(`\nMotoTalkie Offline LAN Server running (${proto.toUpperCase()} + WebSocket):`);
  console.log(`  Local:   ${proto}://localhost:${PORT}`);
  const nets = os.networkInterfaces();
  for (const name of Object.keys(nets)) {
    for (const iface of nets[name] || []) {
      if (iface.family === "IPv4" && !iface.internal) {
        console.log(`  Wi-Fi:   ${proto}://${iface.address}:${PORT}`);
      }
    }
  }
  if (!useHttps) {
    console.log("\nNote: Mobile browsers require HTTPS for mic/camera on non-localhost IPs.");
    console.log("Place cert.pem & key.pem next to server.js for HTTPS, or enable chrome://flags/#unsafely-treat-insecure-origin-as-secure.\n");
  }
});
