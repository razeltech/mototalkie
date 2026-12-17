package com.razeltech.mototalkie;

import android.content.Context;
import android.content.res.AssetManager;
import android.os.Build;
import java.io.*;
import java.math.BigInteger;
import java.net.*;
import java.security.*;
import java.security.cert.CertificateFactory;
import java.security.cert.X509Certificate;
import java.util.*;
import java.util.concurrent.ConcurrentHashMap;
import java.util.regex.*;
import javax.net.ssl.*;

/** Dual HTTP/HTTPS static asset server + RFC 6455 WebSocket relay on port 8765. */
public class Hub {
  private static class Client { OutputStream out; String id, code; boolean host; }
  private final Set<Client> clients = ConcurrentHashMap.newKeySet();
  private final Context appContext;
  private volatile SSLSocketFactory sslFactory;
  private volatile String sslIpsSignature = "";
  private volatile byte[] currentCertDer = null;

  public Hub(Context context) {
    this.appContext = context.getApplicationContext();
    this.sslFactory = getOrRefreshSslFactory();
  }

  private static byte[] derTag(int tag, byte[] content) {
    ByteArrayOutputStream b = new ByteArrayOutputStream();
    b.write(tag);
    int len = content.length;
    if (len < 128) b.write(len);
    else if (len < 256) { b.write(0x81); b.write(len); }
    else if (len < 65536) { b.write(0x82); b.write(len >> 8); b.write(len); }
    else { b.write(0x83); b.write(len >> 16); b.write(len >> 8); b.write(len); }
    b.write(content, 0, content.length);
    return b.toByteArray();
  }

  private static byte[] derCat(byte[]... parts) {
    ByteArrayOutputStream b = new ByteArrayOutputStream();
    for (byte[] p : parts) b.write(p, 0, p.length);
    return b.toByteArray();
  }

  private static byte[] derBitString(byte[] data) {
    byte[] padded = new byte[data.length + 1];
    System.arraycopy(data, 0, padded, 1, data.length);
    return derTag(0x03, padded);
  }

  private static List<InetAddress> collectLocalIpv4s() {
    List<InetAddress> out = new ArrayList<>();
    try {
      out.add(InetAddress.getByName("127.0.0.1"));
      for (NetworkInterface nif : Collections.list(NetworkInterface.getNetworkInterfaces())) {
        if (!nif.isUp() || nif.isLoopback()) continue;
        for (InterfaceAddress ia : nif.getInterfaceAddresses()) {
          InetAddress addr = ia.getAddress();
          if (addr instanceof Inet4Address && !addr.isLinkLocalAddress() && !out.contains(addr)) {
            out.add(addr);
          }
        }
      }
    } catch (Exception ignored) {}
    return out;
  }

  private synchronized SSLSocketFactory getOrRefreshSslFactory() {
    List<InetAddress> ips = collectLocalIpv4s();
    StringBuilder sigBuilder = new StringBuilder();
    for (InetAddress ip : ips) sigBuilder.append(ip.getHostAddress()).append(';');
    String sig = sigBuilder.toString();
    if (sslFactory != null && sig.equals(sslIpsSignature)) return sslFactory;

    try {
      KeyPairGenerator kpg = KeyPairGenerator.getInstance("RSA");
      kpg.initialize(2048);
      KeyPair kp = kpg.generateKeyPair();

      byte[] version = derTag(0xa0, derTag(0x02, BigInteger.valueOf(2).toByteArray()));
      byte[] serial = derTag(0x02, new BigInteger(63, new SecureRandom()).abs().add(BigInteger.ONE).toByteArray());
      byte[] sigAlg = derTag(0x30, derCat(
          derTag(0x06, new byte[] { 0x2a, (byte) 0x86, 0x48, (byte) 0x86, (byte) 0xf7, 0x0d, 0x01, 0x01, 0x0b }),
          new byte[] { 0x05, 0x00 }
      ));
      byte[] cnAtv = derTag(0x30, derCat(derTag(0x06, new byte[] { 0x55, 0x04, 0x03 }), derTag(0x0c, "mototalkie.local".getBytes("UTF-8"))));
      byte[] name = derTag(0x30, derTag(0x31, cnAtv));
      byte[] validity = derTag(0x30, derCat(
          derTag(0x17, "240101000000Z".getBytes("US-ASCII")),
          derTag(0x17, "360101000000Z".getBytes("US-ASCII"))
      ));

      ByteArrayOutputStream sanSeq = new ByteArrayOutputStream();
      for (String d : Arrays.asList("mototalkie.local", "localhost")) {
        byte[] raw = derTag(0x82, d.getBytes("US-ASCII"));
        sanSeq.write(raw, 0, raw.length);
      }
      for (InetAddress ip : ips) {
        byte[] raw = derTag(0x87, ip.getAddress());
        sanSeq.write(raw, 0, raw.length);
      }
      byte[] extSan = derTag(0x30, derCat(derTag(0x06, new byte[] { 0x55, 0x1d, 0x11 }), derTag(0x04, derTag(0x30, sanSeq.toByteArray()))));
      byte[] extBc = derTag(0x30, derCat(derTag(0x06, new byte[] { 0x55, 0x1d, 0x13 }), new byte[] { 0x01, 0x01, (byte) 0xff }, derTag(0x04, derTag(0x30, new byte[0]))));
      byte[] exts = derTag(0xa3, derTag(0x30, derCat(extBc, extSan)));

      byte[] tbs = derTag(0x30, derCat(version, serial, sigAlg, name, validity, name, kp.getPublic().getEncoded(), exts));
      Signature signer = Signature.getInstance("SHA256withRSA");
      signer.initSign(kp.getPrivate());
      signer.update(tbs);
      byte[] certDer = derTag(0x30, derCat(tbs, sigAlg, derBitString(signer.sign())));
      this.currentCertDer = certDer;
      X509Certificate cert = (X509Certificate) CertificateFactory.getInstance("X.509").generateCertificate(new ByteArrayInputStream(certDer));

      KeyStore ks = KeyStore.getInstance(KeyStore.getDefaultType());
      char[] pass = "mototalkie".toCharArray();
      ks.load(null, null);
      ks.setKeyEntry("mototalkie", kp.getPrivate(), pass, new java.security.cert.Certificate[] { cert });
      KeyManagerFactory kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
      kmf.init(ks, pass);
      SSLContext sc = SSLContext.getInstance("TLS");
      sc.init(kmf.getKeyManagers(), null, null);
      this.sslFactory = sc.getSocketFactory();
      this.sslIpsSignature = sig;
      return this.sslFactory;
    } catch (Exception e) {
      android.util.Log.w("RideHub", "Dynamic TLS generation failed, trying bundled cert: " + e.getMessage());
      SSLSocketFactory fallback = loadBundledSslFactory(appContext);
      if (fallback != null) this.sslFactory = fallback;
      return this.sslFactory;
    }
  }

  private static SSLSocketFactory loadBundledSslFactory(Context ctx) {
    try {
      int resId = ctx.getResources().getIdentifier("mototalkie_lan", "raw", ctx.getPackageName());
      if (resId == 0) return null;
      KeyStore ks = KeyStore.getInstance("PKCS12");
      char[] pass = "mototalkie".toCharArray();
      try (InputStream is = ctx.getResources().openRawResource(resId)) {
        ks.load(is, pass);
      }
      KeyManagerFactory kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm());
      kmf.init(ks, pass);
      SSLContext sc = SSLContext.getInstance("TLS");
      sc.init(kmf.getKeyManagers(), null, null);
      return sc.getSocketFactory();
    } catch (Exception e) {
      android.util.Log.w("RideHub", "TLS init skipped: " + e.getMessage());
      return null;
    }
  }

  public void start(int port) throws IOException {
    ServerSocket server = new ServerSocket();
    server.setReuseAddress(true);
    server.bind(new InetSocketAddress(port));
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

  private void serveStatic(OutputStream out, String method, String rawPath) throws IOException {
    if (!"GET".equals(method) && !"HEAD".equals(method)) {
      byte[] body = "Method Not Allowed".getBytes("UTF-8");
      out.write(("HTTP/1.1 405 Method Not Allowed\r\nContent-Length: " + body.length + "\r\nConnection: close\r\n\r\n").getBytes("UTF-8"));
      out.write(body);
      out.flush();
      return;
    }
    String clean = rawPath.split("[?#]")[0];
    if (clean.isEmpty() || "/".equals(clean)) clean = "/index.html";
    if (clean.contains("..")) {
      byte[] body = "Forbidden".getBytes("UTF-8");
      out.write(("HTTP/1.1 403 Forbidden\r\nContent-Length: " + body.length + "\r\nConnection: close\r\n\r\n").getBytes("UTF-8"));
      out.write(body);
      out.flush();
      return;
    }
    if ("/mototalkie-ca.cer".equals(clean)) {
      getOrRefreshSslFactory();
      byte[] cert = currentCertDer;
      if (cert != null) {
        String hdr = "HTTP/1.1 200 OK\r\nContent-Type: application/x-x509-ca-cert\r\nContent-Length: " + cert.length + "\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
        out.write(hdr.getBytes("UTF-8"));
        if (!"HEAD".equals(method)) out.write(cert);
        out.flush();
        return;
      }
    }
    String assetPath = "public" + clean;
    AssetManager assets = appContext.getAssets();
    byte[] body;
    try (InputStream is = assets.open(assetPath); ByteArrayOutputStream baos = new ByteArrayOutputStream()) {
      byte[] buf = new byte[8192];
      int n;
      while ((n = is.read(buf)) != -1) baos.write(buf, 0, n);
      body = baos.toByteArray();
    } catch (IOException notFound) {
      byte[] err = "Not Found".getBytes("UTF-8");
      out.write(("HTTP/1.1 404 Not Found\r\nContent-Length: " + err.length + "\r\nConnection: close\r\n\r\n").getBytes("UTF-8"));
      if (!"HEAD".equals(method)) out.write(err);
      out.flush();
      return;
    }
    String mime = mimeTypeFor(clean);
    String hdr = "HTTP/1.1 200 OK\r\nContent-Type: " + mime + "\r\nContent-Length: " + body.length + "\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
    out.write(hdr.getBytes("UTF-8"));
    if (!"HEAD".equals(method)) out.write(body);
    out.flush();
  }

  private static String mimeTypeFor(String path) {
    String lower = path.toLowerCase(Locale.ROOT);
    if (lower.endsWith(".html")) return "text/html; charset=utf-8";
    if (lower.endsWith(".js") || lower.endsWith(".mjs")) return "application/javascript; charset=utf-8";
    if (lower.endsWith(".webmanifest")) return "application/manifest+json; charset=utf-8";
    if (lower.endsWith(".json")) return "application/json; charset=utf-8";
    if (lower.endsWith(".svg")) return "image/svg+xml";
    if (lower.endsWith(".png")) return "image/png";
    if (lower.endsWith(".css")) return "text/css; charset=utf-8";
    return "application/octet-stream";
  }

  private static class PrefixedSocket extends Socket {
    private final Socket inner;
    private final InputStream in;

    PrefixedSocket(Socket inner, int firstByte) throws IOException {
      this.inner = inner;
      PushbackInputStream pb = new PushbackInputStream(inner.getInputStream(), 1);
      pb.unread(firstByte);
      this.in = pb;
    }

    @Override public InputStream getInputStream() { return in; }
    @Override public OutputStream getOutputStream() throws IOException { return inner.getOutputStream(); }
    @Override public InetAddress getInetAddress() { return inner.getInetAddress(); }
    @Override public InetAddress getLocalAddress() { return inner.getLocalAddress(); }
    @Override public int getPort() { return inner.getPort(); }
    @Override public int getLocalPort() { return inner.getLocalPort(); }
    @Override public SocketAddress getRemoteSocketAddress() { return inner.getRemoteSocketAddress(); }
    @Override public SocketAddress getLocalSocketAddress() { return inner.getLocalSocketAddress(); }
    @Override public boolean isConnected() { return inner.isConnected(); }
    @Override public boolean isClosed() { return inner.isClosed(); }
    @Override public boolean isInputShutdown() { return inner.isInputShutdown(); }
    @Override public boolean isOutputShutdown() { return inner.isOutputShutdown(); }
    @Override public int getSoTimeout() throws SocketException { return inner.getSoTimeout(); }
    @Override public void setSoTimeout(int timeout) throws SocketException { inner.setSoTimeout(timeout); }
    @Override public boolean getTcpNoDelay() throws SocketException { return inner.getTcpNoDelay(); }
    @Override public void setTcpNoDelay(boolean on) throws SocketException { inner.setTcpNoDelay(on); }
    @Override public void shutdownInput() throws IOException { inner.shutdownInput(); }
    @Override public void shutdownOutput() throws IOException { inner.shutdownOutput(); }
    @Override public void close() throws IOException { inner.close(); }
  }

  private void serve(Socket rawSock) {
    Client c = new Client();
    Socket activeSock = rawSock;
    try {
      InputStream rawIn = rawSock.getInputStream();
      int first = rawIn.read();
      if (first < 0) { rawSock.close(); return; }

      InputStream inStream;
      OutputStream outStream;
      if (first == 0x16) {
        SSLSocketFactory sf = getOrRefreshSslFactory();
        if (sf != null) {
          String host = rawSock.getInetAddress() != null ? rawSock.getInetAddress().getHostAddress() : "mototalkie.local";
          SSLSocket sslSock = (SSLSocket) sf.createSocket(new PrefixedSocket(rawSock, first), host, rawSock.getPort(), true);
          sslSock.setUseClientMode(false);
          sslSock.startHandshake();
          activeSock = sslSock;
          inStream = sslSock.getInputStream();
          outStream = sslSock.getOutputStream();
        } else {
          PushbackInputStream pb = new PushbackInputStream(rawIn, 1);
          pb.unread(first);
          inStream = pb;
          outStream = rawSock.getOutputStream();
        }
      } else {
        PushbackInputStream pb = new PushbackInputStream(rawIn, 1);
        pb.unread(first);
        inStream = pb;
        outStream = rawSock.getOutputStream();
      }

      DataInputStream in = new DataInputStream(new BufferedInputStream(inStream));
      c.out = outStream;

      String requestLine = in.readLine();
      if (requestLine == null || requestLine.isEmpty()) return;
      String[] reqParts = requestLine.split(" ");
      String method = reqParts.length > 0 ? reqParts[0].toUpperCase(Locale.ROOT) : "GET";
      String path = reqParts.length > 1 ? reqParts[1] : "/";

      String key = null, line;
      while ((line = in.readLine()) != null && !line.isEmpty()) {
        if (line.toLowerCase(Locale.ROOT).startsWith("sec-websocket-key:")) key = line.substring(18).trim();
      }

      if (key == null) {
        serveStatic(c.out, method, path);
        return;
      }

      String accept = Base64.getEncoder().encodeToString(MessageDigest.getInstance("SHA-1")
          .digest((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").getBytes("UTF-8")));
      c.out.write(("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n").getBytes("UTF-8"));
      c.out.flush();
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
    } finally {
      clients.remove(c);
      try { activeSock.close(); } catch (Exception ignored) {}
    }
  }
}
