import fs from "node:fs";
import path from "node:path";

const root = path.resolve(import.meta.dirname, "..");
const javaSrc = path.join(root, "app", "src", "main", "java", "com", "razeltech", "mototalkie");
const javaDst = path.join(root, "android", "app", "src", "main", "java", "com", "razeltech", "mototalkie");
const manifestPath = path.join(root, "android", "app", "src", "main", "AndroidManifest.xml");

if (!fs.existsSync(path.join(root, "android"))) {
  console.error("Run 'npx cap add android' first.");
  process.exit(1);
}

fs.mkdirSync(javaDst, { recursive: true });
for (const file of fs.readdirSync(javaSrc)) {
  if (file.endsWith(".java")) {
    const src = fs.readFileSync(path.join(javaSrc, file), "utf8").replace(/^\uFEFF/, "");
    fs.writeFileSync(path.join(javaDst, file), src, "utf8");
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
