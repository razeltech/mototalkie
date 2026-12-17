package com.razeltech.mototalkie;
import android.content.*;
import android.net.wifi.WifiManager;
import androidx.core.content.ContextCompat;
import com.getcapacitor.*;
import com.getcapacitor.annotation.CapacitorPlugin;
import java.net.*;
import java.util.*;

@CapacitorPlugin(name = "Ride")
public class RidePlugin extends Plugin {
  private static final int HUB_PORT = 8765, FIND_PORT = 8766;
  private volatile String code;

  @Override public void load() {
    try { new Hub().start(HUB_PORT); } catch (Exception e) { android.util.Log.e("Ride", "hub", e); }
    new Thread(() -> {
      while (true) {
        String c = code;
        if (c != null) try (DatagramSocket s = new DatagramSocket()) {
          s.setBroadcast(true);
          byte[] d = ("MOTOTALKIE|" + c).getBytes("UTF-8");
          // send on every network, including this phone's own hotspot
          for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces()))
            for (InterfaceAddress a : n.getInterfaceAddresses())
              if (a.getBroadcast() != null) s.send(new DatagramPacket(d, d.length, a.getBroadcast(), FIND_PORT));
        } catch (Exception ignored) {}
        try { Thread.sleep(1000); } catch (InterruptedException e) { return; }
      }
    }).start();
  }
  @PluginMethod public void advertise(PluginCall call) { code = call.getString("code"); call.resolve(); }

  @PluginMethod public void find(PluginCall call) {
    new Thread(() -> {
      WifiManager.MulticastLock lock = ((WifiManager) getContext().getApplicationContext()
          .getSystemService(Context.WIFI_SERVICE)).createMulticastLock("mototalkie");
      lock.acquire();
      JSObject out = new JSObject();
      try (DatagramSocket s = new DatagramSocket(null)) {
        s.setReuseAddress(true);
        s.bind(new InetSocketAddress(FIND_PORT));
        s.setSoTimeout(2500);
        DatagramPacket p = new DatagramPacket(new byte[64], 64);
        s.receive(p);
        if (new String(p.getData(), 0, p.getLength(), "UTF-8").startsWith("MOTOTALKIE|"))
          out.put("ip", p.getAddress().getHostAddress());
      } catch (Exception ignored) {
      } finally { lock.release(); }
      call.resolve(out);
    }).start();
  }

  @PluginMethod public void start(PluginCall call) {
    try {
      ContextCompat.startForegroundService(getContext(), new Intent(getContext(), RideService.class));
      call.resolve();
    } catch (Exception e) { call.reject(e.getMessage()); }
  }
  @PluginMethod public void stop(PluginCall call) {
    getContext().stopService(new Intent(getContext(), RideService.class));
    call.resolve();
  }
}
