import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";

const root = path.resolve(import.meta.dirname, "..");
const javaSrc = path.join(root, "app", "src", "main", "java", "com", "razeltech", "mototalkie");
const javaDst = path.join(root, "android", "app", "src", "main", "java", "com", "razeltech", "mototalkie");
const rawDst = path.join(root, "android", "app", "src", "main", "res", "raw");
const manifestPath = path.join(root, "android", "app", "src", "main", "AndroidManifest.xml");

if (!fs.existsSync(path.join(root, "android"))) {
  console.error("Run 'npx cap add android' first.");
  process.exit(1);
}

fs.mkdirSync(rawDst, { recursive: true });
const p12Path = path.join(rawDst, "mototalkie_lan.p12");
if (!fs.existsSync(p12Path)) {
  try {
    execFileSync("keytool", [
      "-genkeypair",
      "-alias", "mototalkie",
      "-keyalg", "RSA",
      "-keysize", "2048",
      "-validity", "3650",
      "-storetype", "PKCS12",
      "-keystore", p12Path,
      "-storepass", "mototalkie",
      "-keypass", "mototalkie",
      "-dname", "CN=mototalkie.local,O=RazelTech",
      "-ext", "SAN=dns:mototalkie.local,dns:localhost,ip:127.0.0.1,ip:192.168.43.1,ip:192.168.137.1,ip:192.168.1.1,ip:192.168.0.1,ip:10.0.0.1",
    ], { stdio: "inherit" });
  } catch (e) {
    console.warn("keytool not available; HTTPS static server on Android will be disabled:", e.message);
  }
}

const resSrc = path.join(root, "app", "src", "main", "res");
const resDst = path.join(root, "android", "app", "src", "main", "res");

fs.mkdirSync(javaDst, { recursive: true });
for (const file of fs.readdirSync(javaSrc)) {
  if (file.endsWith(".java")) {
    const src = fs.readFileSync(path.join(javaSrc, file), "utf8").replace(/^\uFEFF/, "");
    fs.writeFileSync(path.join(javaDst, file), src, "utf8");
  }
}

if (fs.existsSync(resSrc)) {
  // Remove Capacitor's default splash.png across drawable* so drawable/splash.xml does not collide
  for (const sub of fs.readdirSync(resDst)) {
    if (sub === "drawable" || sub.startsWith("drawable-")) {
      const defSplash = path.join(resDst, sub, "splash.png");
      if (fs.existsSync(defSplash)) fs.unlinkSync(defSplash);
    }
  }
  for (const sub of fs.readdirSync(resSrc)) {
    const srcDir = path.join(resSrc, sub);
    if (!fs.statSync(srcDir).isDirectory()) continue;
    const dstDir = path.join(resDst, sub);
    fs.mkdirSync(dstDir, { recursive: true });
    for (const file of fs.readdirSync(srcDir)) {
      fs.copyFileSync(path.join(srcDir, file), path.join(dstDir, file));
    }
  }
}

const rootGradlePath = path.join(root, "android", "build.gradle");
if (fs.existsSync(rootGradlePath)) {
  let gradle = fs.readFileSync(rootGradlePath, "utf8");
  const mirror = 'maven { url "https://maven-central.storage-download.googleapis.com/maven2" }';
  if (!gradle.includes("maven-central.storage-download.googleapis.com")) {
    gradle = gradle.replace(/mavenCentral\(\)/g, `${mirror}\n        mavenCentral()`);
    fs.writeFileSync(rootGradlePath, gradle, "utf8");
  }
}

let manifest = fs.readFileSync(manifestPath, "utf8");
const permissions = [
  "android.permission.RECORD_AUDIO",
  "android.permission.MODIFY_AUDIO_SETTINGS",
  "android.permission.CAMERA",
  "android.permission.WAKE_LOCK",
  "android.permission.ACCESS_WIFI_STATE",
  "android.permission.CHANGE_WIFI_MULTICAST_STATE",
  "android.permission.FOREGROUND_SERVICE",
  "android.permission.FOREGROUND_SERVICE_MICROPHONE",
  "android.permission.POST_NOTIFICATIONS",
];

for (const perm of permissions) {
  if (!manifest.includes(perm)) {
    manifest = manifest.replace(
      "<application",
      `    <uses-permission android:name="${perm}" />\n    <application`
    );
  }
}

if (!manifest.includes("android:usesCleartextTraffic")) {
  manifest = manifest.replace(
    "<application",
    `<application\n        android:usesCleartextTraffic="true"`
  );
}

if (!manifest.includes("RideService")) {
  manifest = manifest.replace(
    "</application>",
    `        <service\n            android:name=".RideService"\n            android:exported="false"\n            android:foregroundServiceType="microphone" />\n    </application>`
  );
}

fs.writeFileSync(manifestPath, manifest, "utf8");
console.log("Configured Android Java plugin sources and AndroidManifest.xml.");
