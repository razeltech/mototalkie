using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MotoTalkie.Windows;

/// <summary>
/// Provides LAN IP selection, ephemeral self-signed TLS cert (mototalkie.local + LAN IPs),
/// and a lightweight UDP mDNS responder for mototalkie.local.
/// </summary>
public sealed class LanNetwork : IDisposable
{
    private const int MdnsPort = 5353;
    private static readonly IPAddress MdnsMulticastIp = IPAddress.Parse("224.0.0.251");
    public const string LocalDomain = "mototalkie.local";

    private readonly CancellationTokenSource _cts = new();
    private volatile bool _advertising;

    public static IPAddress? GetPreferredLanIpv4()
    {
        IPAddress? fallback = null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            var desc = (nic.Description + " " + nic.Name).ToLowerInvariant();
            bool looksVirtual = desc.Contains("virtual") || desc.Contains("hyper-v")
                || desc.Contains("vmware") || desc.Contains("vbox")
                || desc.Contains("wsl") || desc.Contains("tailscale")
                || desc.Contains("loopback");

            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var bytes = ua.Address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254) continue; // Skip link-local APIPA

                if (!looksVirtual && (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                    || desc.Contains("wi-fi") || desc.Contains("wifi")
                    || desc.Contains("hotspot") || desc.Contains("direct")))
                {
                    return ua.Address;
                }
                if (!looksVirtual && fallback == null) fallback = ua.Address;
                fallback ??= ua.Address;
            }
        }
        return fallback;
    }

    public static List<IPAddress> GetAllLanIpv4s()
    {
        var list = new List<IPAddress> { IPAddress.Loopback };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    list.Add(ua.Address);
            }
        }
        return list;
    }

    public static (X509Certificate2 serverCert, byte[] caCerBytes) CreateLocalTlsCertificateBundle()
    {
        var certDir = Path.Combine(AppContext.BaseDirectory, "WebView2Data", "certs");
        Directory.CreateDirectory(certDir);
        var caPfxPath = Path.Combine(certDir, "mototalkie-ca.pfx");
        var caCerPath = Path.Combine(certDir, "mototalkie-ca.cer");

        X509Certificate2 caCert;
        if (File.Exists(caPfxPath))
        {
            try
            {
                caCert = X509CertificateLoader.LoadPkcs12FromFile(caPfxPath, ReadOnlySpan<char>.Empty, X509KeyStorageFlags.Exportable);
                if (caCert.NotAfter < DateTime.UtcNow.AddDays(30))
                {
                    caCert.Dispose();
                    caCert = CreateAndSaveLocalRootCa(caPfxPath, caCerPath);
                }
            }
            catch
            {
                caCert = CreateAndSaveLocalRootCa(caPfxPath, caCerPath);
            }
        }
        else
        {
            caCert = CreateAndSaveLocalRootCa(caPfxPath, caCerPath);
        }

        byte[] caCerBytes = caCert.Export(X509ContentType.Cert);
        if (!File.Exists(caCerPath))
        {
            try { File.WriteAllBytes(caCerPath, caCerBytes); } catch { }
        }
        var caBytesCopy = caCerBytes.ToArray();
        var caThumb = caCert.Thumbprint;
        _ = Task.Run(() => TryEnsureUserRootTrust(caThumb, caBytesCopy));

        using var leafRsa = RSA.Create(2048);
        var req = new CertificateRequest(
            $"CN={LocalDomain}",
            leafRsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );

        req.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(LocalDomain);
        san.AddDnsName("localhost");
        foreach (var ip in GetAllLanIpv4s())
        {
            san.AddIpAddress(ip);
        }
        req.CertificateExtensions.Add(san.Build());

        var now = DateTimeOffset.UtcNow;
        byte[] serial = RandomNumberGenerator.GetBytes(12);
        serial[0] &= 0x7F;
        using var signedLeaf = req.Create(caCert, now.AddMinutes(-5), now.AddDays(365), serial);
        using var leafWithKey = signedLeaf.CopyWithPrivateKey(leafRsa);
        var pfxBytes = leafWithKey.Export(X509ContentType.Pfx);
        var serverCert = X509CertificateLoader.LoadPkcs12(pfxBytes, ReadOnlySpan<char>.Empty, X509KeyStorageFlags.Exportable);
        caCert.Dispose();
        return (serverCert, caCerBytes);
    }

    private static X509Certificate2 CreateAndSaveLocalRootCa(string caPfxPath, string caCerPath)
    {
        using var caRsa = RSA.Create(2048);
        var caReq = new CertificateRequest(
            "CN=MotoTalkie Local Root CA, O=RazelTech",
            caRsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));

        var now = DateTimeOffset.UtcNow;
        using var ca = caReq.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
        var pfx = ca.Export(X509ContentType.Pfx);
        File.WriteAllBytes(caPfxPath, pfx);
        File.WriteAllBytes(caCerPath, ca.Export(X509ContentType.Cert));
        return X509CertificateLoader.LoadPkcs12(pfx, ReadOnlySpan<char>.Empty, X509KeyStorageFlags.Exportable);
    }

    private static void TryEnsureUserRootTrust(string thumbprint, byte[] caCerBytes)
    {
        if (!Environment.UserInteractive) return;
        if (string.Equals(Environment.GetEnvironmentVariable("MOTOTALKIE_SKIP_ROOT_STORE"), "1", StringComparison.Ordinal)) return;
        try
        {
            using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            var existing = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, false);
            if (existing.Count == 0)
            {
                using var pubOnly = X509CertificateLoader.LoadCertificate(caCerBytes);
                store.Add(pubOnly);
            }
        }
        catch
        {
            // User declined prompt or store unavailable; HTTPS still works with manual browser exception
        }
    }

    public void SetMdnsAdvertising(bool enabled)
    {
        _advertising = enabled;
    }

    public void StartMdnsResponder()
    {
        _ = Task.Run(() => MdnsLoopAsync(_cts.Token));
    }

    private async Task MdnsLoopAsync(CancellationToken ct)
    {
        UdpClient? udp = null;
        try
        {
            udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, MdnsPort));
            foreach (var ip in GetAllLanIpv4s())
            {
                if (IPAddress.IsLoopback(ip)) continue;
                try { udp.JoinMulticastGroup(MdnsMulticastIp, ip); } catch { }
            }
            try { udp.JoinMulticastGroup(MdnsMulticastIp); } catch { }
        }
        catch
        {
            udp?.Dispose();
            return;
        }

        using (udp)
        {
            var mcastEndpoint = new IPEndPoint(MdnsMulticastIp, MdnsPort);
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var res = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                    if (!_advertising) continue;
                    if (!IsQueryForMototalkieLocal(res.Buffer)) continue;

                    var lanIp = GetPreferredLanIpv4();
                    if (lanIp == null) continue;

                    var reply = BuildMdnsResponsePacket(lanIp);
                    await udp.SendAsync(reply, reply.Length, mcastEndpoint).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Ignore malformed mDNS packets
                }
            }
        }
    }

    private static bool IsQueryForMototalkieLocal(byte[] packet)
    {
        if (packet.Length < 12) return false;
        // QR bit (0x8000) == 0 means query
        if ((packet[2] & 0x80) != 0) return false;
        int qdCount = (packet[4] << 8) | packet[5];
        if (qdCount < 1) return false;

        int offset = 12;
        for (int q = 0; q < qdCount && offset < packet.Length; q++)
        {
            var name = ReadDnsName(packet, ref offset);
            if (offset + 4 > packet.Length) break;
            int qType = (packet[offset] << 8) | packet[offset + 1];
            offset += 4;
            if (string.Equals(name, LocalDomain, StringComparison.OrdinalIgnoreCase) && (qType == 1 || qType == 255))
            {
                return true;
            }
        }
        return false;
    }

    private static string ReadDnsName(byte[] data, ref int offset)
    {
        var sb = new StringBuilder();
        int safety = 0;
        while (offset < data.Length && safety++ < 64)
        {
            byte len = data[offset++];
            if (len == 0) break;
            if ((len & 0xC0) == 0xC0)
            {
                if (offset < data.Length) offset++;
                break;
            }
            if (offset + len > data.Length) break;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.ASCII.GetString(data, offset, len));
            offset += len;
        }
        return sb.ToString();
    }

    private static byte[] BuildMdnsResponsePacket(IPAddress ip)
    {
        var ipBytes = ip.GetAddressBytes();
        using var ms = new MemoryStream(64);
        // Header: ID=0, Flags=0x8400 (Response + Authoritative), QD=0, AN=1, NS=0, AR=0
        ms.Write(new byte[] { 0x00, 0x00, 0x84, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00 });
        // Name: mototalkie.local
        WriteDnsLabel(ms, "mototalkie");
        WriteDnsLabel(ms, "local");
        ms.WriteByte(0x00);
        // Type A (1), Class IN + cache-flush (0x8001), TTL=60s, RDLength=4
        ms.Write(new byte[] { 0x00, 0x01, 0x80, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04 });
        ms.Write(ipBytes, 0, 4);
        return ms.ToArray();
    }

    private static void WriteDnsLabel(Stream s, string label)
    {
        var bytes = Encoding.ASCII.GetBytes(label);
        s.WriteByte((byte)bytes.Length);
        s.Write(bytes, 0, bytes.Length);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
