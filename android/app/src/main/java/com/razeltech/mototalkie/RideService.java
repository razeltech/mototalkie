package com.razeltech.mototalkie;
import android.app.*;
import android.content.*;
import android.content.pm.ServiceInfo;
import android.net.wifi.WifiManager;
import android.os.*;

public class RideService extends Service {
  private PowerManager.WakeLock cpu;
  private WifiManager.WifiLock wifi;
  @Override public IBinder onBind(Intent i) { return null; }
  @Override public void onCreate() {
    super.onCreate();
    if (Build.VERSION.SDK_INT >= 26) getSystemService(NotificationManager.class).createNotificationChannel(
      new NotificationChannel("ride", "Active ride", NotificationManager.IMPORTANCE_LOW));
    Notification.Builder b = Build.VERSION.SDK_INT >= 26 ? new Notification.Builder(this, "ride") : new Notification.Builder(this);
    Notification n = b.setContentTitle("Ride in progress").setContentText("Tap to return to your group")
      .setSmallIcon(android.R.drawable.ic_btn_speak_now).setOngoing(true)
      .setContentIntent(PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class), PendingIntent.FLAG_IMMUTABLE)).build();
    if (Build.VERSION.SDK_INT >= 30) startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE);
    else startForeground(1, n);
    cpu = ((PowerManager) getSystemService(POWER_SERVICE)).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "mototalkie:ride");
    cpu.acquire(12 * 60 * 60 * 1000L);
    wifi = ((WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE)).createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "mototalkie:wifi");
    wifi.acquire();
  }
  @Override public void onDestroy() {
    if (cpu != null && cpu.isHeld()) cpu.release();
    if (wifi != null && wifi.isHeld()) wifi.release();
    super.onDestroy();
  }
  @Override public void onTaskRemoved(Intent i) { stopSelf(); }
}
