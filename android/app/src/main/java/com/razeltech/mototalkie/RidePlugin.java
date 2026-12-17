package com.razeltech.mototalkie;

import android.content.*;
import android.net.wifi.WifiManager;
import androidx.core.content.ContextCompat;
import com.getcapacitor.*;
import com.getcapacitor.annotation.CapacitorPlugin;
import java.io.*;
import java.net.*;
import java.util.*;

@CapacitorPlugin(name = "Ride")
public class RidePlugin extends Plugin {
  private static final int HUB_PORT = 8765, FIND_PORT = 8766, MDNS_PORT = 5353;
  private static final String LOCAL_DOMAIN = "mototalkie.local";
  private volatile String code;

  @Override public void load() {
    try { new Hub(getContext()).start(HUB_PORT); } catch (Exception e) { android.util.Log.e("Ride", "hub", e); }

    new Thread(() -> {
      while (true) {
        String c = code;
        if (c != null) try (DatagramSocket s = new DatagramSocket()) {
          s.setBroadcast(true);
          byte[] d = ("MOTOTALKIE|" + c).getBytes("UTF-8");
          for (NetworkInterface n : Collections.list(NetworkInterface.getNetworkInterfaces()))
            for (InterfaceAddress a : n.getInterfaceAddresses())
              if (a.getBroadcast() != null) s.send(new DatagramPacket(d, d.length, a.getBroadcast(), FIND_PORT));
        } catch (Exception ignored) {}
        try { Thread.sleep(1000); } catch (InterruptedException e) { return; }
      }
    }).start();

    new Thread(this::runMdnsResponder).start();
  }

  private void runMdnsResponder() {
    WifiManager.MulticastLock lock = null;
    try {
      WifiManager wm = (WifiManager) getContext().getApplicationContext().getSystemService(Context.WIFI_SERVICE);
      if (wm != null) {
        lock = wm.createMulticastLock("mototalkie-mdns");
        lock.setReferenceCounted(false);
        lock.acquire();
      }
      InetAddress group = InetAddress.getByName("224.0.0.251");
      try (MulticastSocket ms = new MulticastSocket(MDNS_PORT)) {
        ms.setReuseAddress(true);
        ms.joinGroup(group);
        byte[] buf = new byte[512];
        while (true) {
          DatagramPacket pkt = new DatagramPacket(buf, buf.length);
          ms.receive(pkt);
          if (code == null) continue;
          if (!isQueryForMototalkieLocal(pkt.getData(), pkt.getLength())) continue;
          InetAddress ip = getPreferredLanIpv4();
          if (ip == null) continue;
          byte[] reply = buildMdnsResponse(ip.getAddress());
          ms.send(new DatagramPacket(reply, reply.length, group, MDNS_PORT));
        }
      }
    } catch (Exception e) {
      android.util.Log.w("RideMdns", "mDNS responder stopped: " + e.getMessage());
    } finally {
      if (lock != null && lock.isHeld()) try { lock.release(); } catch (Exception ignored) {}
    }
  }

  private static boolean isQueryForMototalkieLocal(byte[] data, int len) {
    if (len < 12 || (data[2] & 0x80) != 0) return false;
    int qd = ((data[4] & 0xFF) << 8) | (data[5] & 0xFF);
    int idx = 12;
    for (int q = 0; q < qd && idx < len; q++) {
      StringBuilder sb = new StringBuilder();
      while (idx < len) {
        int l = data[idx++] & 0xFF;
        if (l == 0) break;
        if ((l & 0xC0) == 0xC0) { if (idx < len) idx++; break; }
        if (idx + l > len) break;
        if (sb.length() > 0) sb.append('.');
        sb.append(new String(data, idx, l));
        idx += l;
      }
      if (idx + 4 > len) break;
      int qType = ((data[idx] & 0xFF) << 8) | (data[idx + 1] & 0xFF);
      idx += 4;
      if (LOCAL_DOMAIN.equalsIgnoreCase(sb.toString()) && (qType == 1 || qType == 255)) return true;
    }
    return false;
  }

  private static byte[] buildMdnsResponse(byte[] ipBytes) throws IOException {
    ByteArrayOutputStream baos = new ByteArrayOutputStream(64);
    baos.write(new byte[] { 0x00, 0x00, (byte) 0x84, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00 });
    byte[] a = "mototalkie".getBytes("US-ASCII");
    byte[] b = "local".getBytes("US-ASCII");
    baos.write(a.length); baos.write(a);
    baos.write(b.length); baos.write(b);
    baos.write(0);
    baos.write(new byte[] { 0x00, 0x01, (byte) 0x80, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04 });
    baos.write(ipBytes, 0, 4);
    return baos.toByteArray();
  }

  private static InetAddress getPreferredLanIpv4() {
    try {
      InetAddress fallback = null;
      for (NetworkInterface nif : Collections.list(NetworkInterface.getNetworkInterfaces())) {
        if (!nif.isUp() || nif.isLoopback()) continue;
        String name = nif.getName().toLowerCase(Locale.ROOT);
        for (InterfaceAddress ia : nif.getInterfaceAddresses()) {
          InetAddress addr = ia.getAddress();
          if (!(addr instanceof Inet4Address) || addr.isLinkLocalAddress()) continue;
          if (name.contains("wlan") || name.contains("ap") || name.contains("swlan")) return addr;
          if (fallback == null) fallback = addr;
        }
      }
      return fallback;
    } catch (Exception e) {
      return null;
    }
  }

  @PluginMethod public void advertise(PluginCall call) { code = call.getString("code"); call.resolve(); }

  @PluginMethod public void getLanIp(PluginCall call) {
    InetAddress ip = getPreferredLanIpv4();
    JSObject out = new JSObject();
    out.put("ip", ip != null ? ip.getHostAddress() : "");
    call.resolve(out);
  }

  @PluginMethod public void getJoinUrl(PluginCall call) {
    String c = call.getString("code", "");
    String suffix = (c != null && !c.isEmpty()) ? ("?join=" + c) : "";
    InetAddress ip = getPreferredLanIpv4();
    String host = (ip != null) ? ip.getHostAddress() : LOCAL_DOMAIN;
    JSObject out = new JSObject();
    out.put("url", "https://" + host + ":" + HUB_PORT + "/" + suffix);
    call.resolve(out);
  }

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
