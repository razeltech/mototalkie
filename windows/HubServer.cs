using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MotoTalkie.Windows;

/// <summary>
/// Zero-dependency RFC 6455 WebSocket signaling relay matching server.js and Android Hub.java routing rules.
/// </summary>
public sealed class HubServer : IDisposable
{
    private const int MaxFrameBytes = 1_048_576;
    private const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private sealed class ClientSession
    {
        public required TcpClient Tcp { get; init; }
        public required NetworkStream Stream { get; init; }
        public SemaphoreSlim WriteLock { get; } = new(1, 1);
        public string? Id { get; set; }
        public string? Code { get; set; }
        public bool IsHost { get; set; }
    }

    private readonly ConcurrentDictionary<ClientSession, byte> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private TcpListener? _listener;

    public int Port { get; }

    public HubServer(int port = 8765)
    {
        Port = port;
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
        await using (var stream = tcp.GetStream())
        {
            var session = new ClientSession { Tcp = tcp, Stream = stream };
            try
            {
                var key = await ReadHandshakeKeyAsync(stream, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(key)) return;

                var accept = Convert.ToBase64String(
                    SHA1.HashData(Encoding.UTF8.GetBytes(key + WsGuid))
                );
                var response = Encoding.UTF8.GetBytes(
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n"
                );
                await stream.WriteAsync(response, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);

                _clients.TryAdd(session, 0);

                while (!ct.IsCancellationRequested)
                {
                    var frame = await ReadFrameAsync(stream, ct).ConfigureAwait(false);
                    if (frame == null) break;

                    var (opcode, payload) = frame.Value;
                    if (opcode == 0x8) break; // Close
                    if (opcode == 0x9)        // Ping -> Pong
                    {
                        await SendFrameAsync(session, 0xA, payload, ct).ConfigureAwait(false);
                        continue;
                    }
                    if (opcode != 0x1) continue; // Text frames only

                    RouteMessage(session, payload, ct);
                }
            }
            catch
            {
                // Client disconnected or malformed frame
            }
            finally
            {
                _clients.TryRemove(session, out _);
                session.WriteLock.Dispose();
            }
        }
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

    private static async Task<string?> ReadHandshakeKeyAsync(NetworkStream stream, CancellationToken ct)
    {
        var headerBuf = new List<byte>(1024);
        var single = new byte[1];
        while (headerBuf.Count < 8192)
        {
            var n = await stream.ReadAsync(single, ct).ConfigureAwait(false);
            if (n == 0) return null;
            headerBuf.Add(single[0]);
            var count = headerBuf.Count;
            if (count >= 4 &&
                headerBuf[count - 4] == '\r' && headerBuf[count - 3] == '\n' &&
                headerBuf[count - 2] == '\r' && headerBuf[count - 1] == '\n')
            {
                break;
            }
        }

        var rawHeaders = Encoding.UTF8.GetString(headerBuf.ToArray());
        foreach (var line in rawHeaders.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
            {
                return line["Sec-WebSocket-Key:".Length..].Trim();
            }
        }
        return null;
    }

    private static async Task<(int opcode, byte[] payload)?> ReadFrameAsync(NetworkStream stream, CancellationToken ct)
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

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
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
        _cts.Dispose();
    }
}
