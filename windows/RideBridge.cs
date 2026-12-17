using System.Runtime.InteropServices;
using System.Text.Json;

namespace MotoTalkie.Windows;

/// <summary>
/// COM-visible host bridge exposed to WebView2 as window.chrome.webview.hostObjects.ride.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public sealed class RideBridge
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private readonly BeaconDiscovery _discovery;
    private readonly LanNetwork _lan;
    private readonly int _hubPort;

    public RideBridge(BeaconDiscovery discovery, LanNetwork lan, int hubPort = 8765)
    {
        _discovery = discovery;
        _lan = lan;
        _hubPort = hubPort;
    }

    public void Advertise(string? code)
    {
        _discovery.SetAdvertiseCode(code);
        _lan.SetMdnsAdvertising(!string.IsNullOrWhiteSpace(code));
    }

    public async Task<string> Find()
    {
        var ip = await _discovery.FindHostIpAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(ip)) return "{}";
        return JsonSerializer.Serialize(new { ip });
    }

    public string GetJoinUrl(string? code)
    {
        var clean = string.IsNullOrWhiteSpace(code) ? "" : code.Trim();
        var suffix = string.IsNullOrEmpty(clean) ? "" : $"?join={Uri.EscapeDataString(clean)}";
        var host = LanNetwork.GetPreferredLanIpv4()?.ToString() ?? LanNetwork.LocalDomain;
        return $"https://{host}:{_hubPort}/{suffix}";
    }

    public string GetLanIp()
    {
        return LanNetwork.GetPreferredLanIpv4()?.ToString() ?? "127.0.0.1";
    }

    public void Start()
    {
        SetThreadExecutionState(EsContinuous | EsSystemRequired);
    }

    public void Stop()
    {
        SetThreadExecutionState(EsContinuous);
    }
}
