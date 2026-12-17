package com.razeltech.mototalkie;
import java.io.*;
import java.net.*;
import java.security.MessageDigest;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.*;

/** WebSocket relay, same routing rules as server.js. */
public class Hub {
  private static class Client { OutputStream out; String id, code; boolean host; }
  private final Set<Client> clients = ConcurrentHashMap.newKeySet();

  public void start(int port) throws IOException {
    ServerSocket server = new ServerSocket(port);
    new Thread(() -> {
      while (true) try { Socket s = server.accept(); new Thread(() -> serve(s)).start(); } catch (IOException e) { return; }
    }).start();
  }

  private static String field(String json, String key) {
    Matcher m = Pattern.compile("\"" + key + "\":\"([^\"\\\\]*)\"").matcher(json);
    return m.find() ? m.group(1) : null;
  }

  private static void send(Client c, int opcode, byte[] p) {
    try {
      synchronized (c) {
        DataOutputStream o = new DataOutputStream(new BufferedOutputStream(c.out));
        o.write(0x80 | opcode);
        if (p.length < 126) o.write(p.length);
        else if (p.length < 65536) { o.write(126); o.writeShort(p.length); }
        else { o.write(127); o.writeLong(p.length); }
        o.write(p); o.flush();
      }
    } catch (IOException ignored) {}
  }

  private void serve(Socket s) {
    Client c = new Client();
    try (Socket sock = s) {
      DataInputStream in = new DataInputStream(new BufferedInputStream(sock.getInputStream()));
      c.out = sock.getOutputStream();
      String key = null, line;
      while ((line = in.readLine()) != null && !line.isEmpty())
        if (line.toLowerCase(Locale.ROOT).startsWith("sec-websocket-key:")) key = line.substring(18).trim();
      if (key == null) return;
      String accept = Base64.getEncoder().encodeToString(MessageDigest.getInstance("SHA-1")
          .digest((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").getBytes("UTF-8")));
      c.out.write(("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n").getBytes("UTF-8"));
      clients.add(c);
      while (true) {
        int op = in.readUnsignedByte() & 15, second = in.readUnsignedByte();
        long len = second & 127;
        if (len == 126) len = in.readUnsignedShort(); else if (len == 127) len = in.readLong();
        if (len < 0 || len > 1048576) return;
        byte[] mask = new byte[4];
        if ((second & 128) != 0) in.readFully(mask);
        byte[] p = new byte[(int) len];
        in.readFully(p);
        for (int i = 0; i < p.length; i++) p[i] ^= mask[i % 4];
        if (op == 8) return;
        if (op == 9) { send(c, 10, p); continue; }
        if (op != 1) continue;
        String msg = new String(p, "UTF-8"), from = field(msg, "from"), to = field(msg, "to"), code = field(msg, "rideCode");
        if (from != null) c.id = from;
        if (code != null) c.code = code;
        if ("HOST_BEACON".equals(field(msg, "type"))) c.host = true;
        for (Client o : clients)
          if (o != c && (to == null || to.equals(o.id) || (o.host && to.equals("mototalkie-v3-host-" + o.code)))) send(o, 1, p);
      }
    } catch (Exception ignored) {
    } finally { clients.remove(c); }
  }
}
