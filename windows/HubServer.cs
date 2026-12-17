using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MotoTalkie.Windows;

/// <summary>
/// Dual HTTP/HTTPS static file server + RFC 6455 WebSocket (ws/wss) signaling relay on one port.
/// Automatically detects TLS ClientHello (0x16) vs plain HTTP/WebSocket traffic.
/// </summary>
public sealed class HubServer : IDisposable
{
    private const int MaxFrameBytes = 1_048_576;
    private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private sealed class ClientSession
    {
        public required TcpClient Tcp { get; init; }
        public required Stream Stream { get; init; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public string? Id { get; set; }
        public string? Code { get; set; }
        public bool IsHost { get; set; }
    }

    private sealed class PrefixedStream : Stream
    {
        private readonly Stream _inner;
        private readonly byte _firstByte;
        private bool _firstRead;

        public PrefixedStream(Stream inner, byte firstByte)
        {
            _inner = inner;
            _firstByte = firstByte;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count == 0) return 0;
            if (!_firstRead)
            {
                _firstRead = true;
                buffer[offset] = _firstByte;
                return 1;
            }
            return _inner.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 0) return 0;
            if (!_firstRead)
            {
                _firstRead = true;
                buffer.Span[0] = _firstByte;
                return 1;
            }
            return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            _inner.WriteAsync(buffer, cancellationToken);
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private readonly ConcurrentDictionary<ClientSession, byte> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly string _wwwroot;
    private readonly X509Certificate2 _tlsCert;
    private TcpListener? _listener;

    public int Port { get; }

    public HubServer(int port = 8765, string? wwwroot = null)
    {
        Port = port;
        _wwwroot = Path.GetFullPath(wwwroot ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        _tlsCert = LanNetwork.CreateLocalTlsCertificate();
    }

    public void Start()
    {
        if (_listener != null) return;
        _listener = new TcpListener(IPAddress.Any, Port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start();
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => ServeClientAsync(tcp, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested) break;
            }
        }
    }

    private async Task ServeClientAsync(TcpClient tcp, CancellationToken ct)
    {
        using (tcp)
        await using (var rawNetStream = tcp.GetStream())
        {
            Stream? activeStream = null;
            ClientSession? session = null;
            try
            {
                var first = new byte[1];
                int n = await rawNetStream.ReadAsync(first, ct).ConfigureAwait(false);
                if (n == 0) return;

                Stream transport = new PrefixedStream(rawNetStream, first[0]);
                if (first[0] == 0x16)
                {
                    var ssl = new SslStream(transport, leaveInnerStreamOpen: false);
                    await ssl.AuthenticateAsServerAsync(
                        new SslServerAuthenticationOptions
                        {
                            ServerCertificate = _tlsCert,
                            ClientCertificateRequired = false,
                            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                        },
                        ct
                    ).ConfigureAwait(false);
                    activeStream = ssl;
                }
                else
                {
                    activeStream = transport;
                }

                var req = await ReadHttpRequestAsync(activeStream, ct).ConfigureAwait(false);
                if (req == null) return;

                if (!string.IsNullOrEmpty(req.Value.wsKey))
                {
                    var accept = Convert.ToBase64String(
                        SHA1.HashData(Encoding.UTF8.GetBytes(req.Value.wsKey + WsGuid))
                    );
                    var wsHeaders = Encoding.UTF8.GetBytes(
                        "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {accept}\r\n\r\n"
                    );
                    await activeStream.WriteAsync(wsHeaders, ct).ConfigureAwait(false);
                    await activeStream.FlushAsync(ct).ConfigureAwait(false);

                    session = new ClientSession { Tcp = tcp, Stream = activeStream };
                    _clients.TryAdd(session, 0);

                    while (!ct.IsCancellationRequested)
                    {
                        var frame = await ReadFrameAsync(activeStream, ct).ConfigureAwait(false);
                        if (frame == null) break;

                        var (opcode, payload) = frame.Value;
                        if (opcode == 0x8) break;
                        if (opcode == 0x9)
                        {
                            await SendFrameAsync(session, 0xA, payload, ct).ConfigureAwait(false);
                            continue;
                        }
                        if (opcode != 0x1) continue;

                        RouteMessage(session, payload, ct);
                    }
                }
                else
                {
                    await ServeStaticFileAsync(activeStream, req.Value.method, req.Value.path, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                // Client disconnected, TLS untrusted abort, or malformed request
            }
            finally
            {
                if (session != null)
                {
                    _clients.TryRemove(session, out _);
                    session.WriteLock.Dispose();
                }
                if (activeStream != null)
                {
                    try { await activeStream.DisposeAsync().ConfigureAwait(false); } catch { }
                }
            }
        }
    }

    private async Task ServeStaticFileAsync(Stream stream, string method, string rawPath, CancellationToken ct)
    {
        if (method != "GET" && method != "HEAD")
        {
            await WriteHttpResponseAsync(stream, "405 Method Not Allowed", "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes("Method Not Allowed"), headOnly: false, ct).ConfigureAwait(false);
            return;
        }

        string cleanPath = rawPath.Split('?', '#')[0];
        try { cleanPath = Uri.UnescapeDataString(cleanPath); } catch { cleanPath = "/"; }
        if (string.IsNullOrEmpty(cleanPath) || cleanPath == "/") cleanPath = "/index.html";

        string rel = cleanPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(Path.Combine(_wwwroot, rel));
        if (!full.StartsWith(_wwwroot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, Path.Combine(_wwwroot, "index.html"), StringComparison.OrdinalIgnoreCase))
        {
            await WriteHttpResponseAsync(stream, "403 Forbidden", "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes("Forbidden"), headOnly: method == "HEAD", ct).ConfigureAwait(false);
            return;
        }

        if (!File.Exists(full))
        {
            await WriteHttpResponseAsync(stream, "404 Not Found", "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes("Not Found"), headOnly: method == "HEAD", ct).ConfigureAwait(false);
            return;
        }

        byte[] body = await File.ReadAllBytesAsync(full, ct).ConfigureAwait(false);
        string contentType = GetMimeType(Path.GetExtension(full));
        await WriteHttpResponseAsync(stream, "200 OK", contentType, body, headOnly: method == "HEAD", ct).ConfigureAwait(false);
    }

    private static async Task WriteHttpResponseAsync(Stream stream, string status, string contentType, byte[] body, bool headOnly, CancellationToken ct)
    {
        var headers = Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Connection: close\r\n\r\n"
        );
        await stream.WriteAsync(headers, ct).ConfigureAwait(false);
        if (!headOnly && body.Length > 0)
        {
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        }
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string GetMimeType(string ext) => ext.ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "application/javascript; charset=utf-8",
        ".webmanifest" => "application/manifest+json; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".css" => "text/css; charset=utf-8",
        _ => "application/octet-stream"
    };

    private static async Task<(string method, string path, string? wsKey)?> ReadHttpRequestAsync(Stream stream, CancellationToken ct)
    {
        var headerBuf = new List<byte>(1024);
        var single = new byte[1];
        while (headerBuf.Count < 8192)
        {
            int n = await stream.ReadAsync(single, ct).ConfigureAwait(false);
            if (n == 0) return null;
            headerBuf.Add(single[0]);
            int count = headerBuf.Count;
            if (count >= 4 &&
                headerBuf[count - 4] == '\r' && headerBuf[count - 3] == '\n' &&
                headerBuf[count - 2] == '\r' && headerBuf[count - 1] == '\n')
            {
                break;
            }
        }

        var lines = Encoding.UTF8.GetString(headerBuf.ToArray())
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;

        string method = parts[0].ToUpperInvariant();
        string path = parts[1];
        string? wsKey = null;

        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
            {
                wsKey = lines[i]["Sec-WebSocket-Key:".Length..].Trim();
            }
        }

        return (method, path, wsKey);
    }

    private void RouteMessage(ClientSession sender, byte[] payload, CancellationToken ct)
    {
        string? from = null;
        string? to = null;
        string? code = null;
        string? type = null;

        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("from", out var fromEl) && fromEl.ValueKind == JsonValueKind.String)
                from = fromEl.GetString();
            if (root.TryGetProperty("to", out var toEl) && toEl.ValueKind == JsonValueKind.String)
                to = toEl.GetString();
            if (root.TryGetProperty("rideCode", out var codeEl) && codeEl.ValueKind == JsonValueKind.String)
                code = codeEl.GetString();
            if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
                type = typeEl.GetString();
        }
        catch
        {
            return;
        }

        if (!string.IsNullOrEmpty(from)) sender.Id = from;
        if (!string.IsNullOrEmpty(code)) sender.Code = code;
        if (type == "HOST_BEACON") sender.IsHost = true;

        foreach (var peer in _clients.Keys)
        {
            if (ReferenceEquals(peer, sender)) continue;
            var matches = string.IsNullOrEmpty(to)
                || to == peer.Id
                || (peer.IsHost && !string.IsNullOrEmpty(peer.Code) && to == $"mototalkie-v3-host-{peer.Code}");
            if (matches)
            {
                _ = SendFrameAsync(peer, 0x1, payload, ct);
            }
        }
    }

    private static async Task<(int opcode, byte[] payload)?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var hdr = new byte[2];
        if (!await ReadExactAsync(stream, hdr, ct).ConfigureAwait(false)) return null;

        int opcode = hdr[0] & 0x0F;
        bool masked = (hdr[1] & 0x80) != 0;
        long len = hdr[1] & 0x7F;

        if (len == 126)
        {
            var ext = new byte[2];
            if (!await ReadExactAsync(stream, ext, ct).ConfigureAwait(false)) return null;
            len = (ext[0] << 8) | ext[1];
        }
        else if (len == 127)
        {
            var ext = new byte[8];
            if (!await ReadExactAsync(stream, ext, ct).ConfigureAwait(false)) return null;
            len = 0;
            for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
        }

        if (len < 0 || len > MaxFrameBytes) return null;

        var mask = new byte[4];
        if (masked && !await ReadExactAsync(stream, mask, ct).ConfigureAwait(false)) return null;

        var payload = new byte[(int)len];
        if (len > 0 && !await ReadExactAsync(stream, payload, ct).ConfigureAwait(false)) return null;

        if (masked)
        {
            for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
        }

        return (opcode, payload);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (n == 0) return false;
            offset += n;
        }
        return true;
    }

    private static async Task SendFrameAsync(ClientSession client, int opcode, byte[] payload, CancellationToken ct)
    {
        try
        {
            await client.WriteLock.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        try
        {
            int headerLen = payload.Length < 126 ? 2 : payload.Length < 65536 ? 4 : 10;
            var frame = new byte[headerLen + payload.Length];
            frame[0] = (byte)(0x80 | opcode);

            if (payload.Length < 126)
            {
                frame[1] = (byte)payload.Length;
            }
            else if (payload.Length < 65536)
            {
                frame[1] = 126;
                frame[2] = (byte)(payload.Length >> 8);
                frame[3] = (byte)(payload.Length & 0xFF);
            }
            else
            {
                frame[1] = 127;
                long l = payload.Length;
                for (int i = 7; i >= 0; i--)
                {
                    frame[2 + i] = (byte)(l & 0xFF);
                    l >>= 8;
                }
            }

            Buffer.BlockCopy(payload, 0, frame, headerLen, payload.Length);
            await client.Stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await client.Stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Ignore broken socket writes
        }
        finally
        {
            client.WriteLock.Release();
        }
    }

    public void Dispose()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        try { _listener?.Stop(); } catch { }
        try { _listener?.Server?.Dispose(); } catch { }
        _listener = null;
        foreach (var c in _clients.Keys)
        {
            try { c.Stream.Close(); } catch { }
            try { c.Tcp.Close(); } catch { }
        }
        _clients.Clear();
        _tlsCert.Dispose();
        _cts.Dispose();
    }
}
