using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace MotoTalkie.Windows;

/// <summary>
/// UDP LAN beacon broadcaster and listener compatible with Android RidePlugin (port 8766).
/// </summary>
public sealed class BeaconDiscovery : IDisposable
{
    public const int DiscoveryPort = 8766;
    private const string Prefix = "MOTOTALKIE|";

    private readonly CancellationTokenSource _cts = new();
    private volatile string? _activeCode;

    public void StartAdvertisingLoop()
    {
        _ = Task.Run(() => BroadcastLoopAsync(_cts.Token));
    }

    public void SetAdvertiseCode(string? code)
    {
        _activeCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
    }

    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var code = _activeCode;
            if (!string.IsNullOrEmpty(code))
            {
                try
                {
                    var bytes = Encoding.UTF8.GetBytes(Prefix + code);
                    using var udp = new UdpClient { EnableBroadcast = true };
                    foreach (var target in GetBroadcastAddresses())
                    {
                        try
                        {
                            await udp.SendAsync(bytes, bytes.Length, new IPEndPoint(target, DiscoveryPort))
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                            // Ignore per-interface broadcast errors
                        }
                    }
                }
                catch
                {
                    // Ignore transient socket failures
                }
            }

            try
            {
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public async Task<string?> FindHostIpAsync(int timeoutMs = 2500)
    {
        var localIps = GetLocalIpStrings();
        using var udp = new UdpClient();
        udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeoutCts.CancelAfter(timeoutMs);

        while (!timeoutCts.IsCancellationRequested)
        {
            try
            {
                var res = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                var msg = Encoding.UTF8.GetString(res.Buffer);
                if (!msg.StartsWith(Prefix, StringComparison.Ordinal)) continue;

                var senderIp = res.RemoteEndPoint.Address.ToString();
                if (localIps.Contains(senderIp)) continue;
                return senderIp;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                break;
            }
        }

        return null;
    }

    private static IEnumerable<IPAddress> GetBroadcastAddresses()
    {
        var results = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (unicast.IPv4Mask == null) continue;

                var ipBytes = unicast.Address.GetAddressBytes();
                var maskBytes = unicast.IPv4Mask.GetAddressBytes();
                var bcast = new byte[4];
                for (int i = 0; i < 4; i++)
                {
                    bcast[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
                }
                results.Add(new IPAddress(bcast));
            }
        }
        return results;
    }

    private static HashSet<string> GetLocalIpStrings()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    set.Add(unicast.Address.ToString());
            }
        }
        return set;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
