# Android build
Run in the project folder (Node.js and Android Studio needed):

    npm init -y
    npm i @capacitor/core @capacitor/cli @capacitor/android
    mkdir www
    cp -r index.html manifest.webmanifest sw.js icon* vendor www/
    npx cap init "MotoTalkie" com.razeltech.mototalkie --web-dir www
    npx cap add android

Copy the four .java files into android/app/src/main/java/com/razeltech/mototalkie/ (replace MainActivity.java).

In android/app/src/main/AndroidManifest.xml, add above <application>:

    <uses-permission android:name="android.permission.RECORD_AUDIO"/>
    <uses-permission android:name="android.permission.MODIFY_AUDIO_SETTINGS"/>
    <uses-permission android:name="android.permission.CAMERA"/>
    <uses-permission android:name="android.permission.WAKE_LOCK"/>
    <uses-permission android:name="android.permission.ACCESS_WIFI_STATE"/>
    <uses-permission android:name="android.permission.FOREGROUND_SERVICE"/>
    <uses-permission android:name="android.permission.FOREGROUND_SERVICE_MICROPHONE"/>
    <uses-permission android:name="android.permission.POST_NOTIFICATIONS"/>

Add inside <application>:

    <service android:name=".RideService" android:exported="false" android:foregroundServiceType="microphone"/>

Also add the attribute android:usesCleartextTraffic="true" to <application>.
In capacitor.config.json add: "android": { "allowMixedContent": true }

Then: npx cap sync && npx cap open android

Test: join a group on two phones, lock both screens for 10 minutes, and talk.
On Android 13+, allow notifications in app settings to see the ride notification.

## Offline hotspot test
1. Phone A: turn on the hotspot (mobile data off), open the app, tap Start a group.
2. Phone B: join that hotspot, open the app, tap Join a group, wait a few seconds, tap Join.
Use one hosting phone per network. If the list stays empty, note whether A is the hotspot phone.
