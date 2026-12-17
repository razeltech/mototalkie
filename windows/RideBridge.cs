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

    public RideBridge(BeaconDiscovery discovery)
    {
        _discovery = discovery;
    }

    public void Advertise(string? code)
    {
        _discovery.SetAdvertiseCode(code);
    }

    public async Task<string> Find()
    {
        var ip = await _discovery.FindHostIpAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(ip)) return "{}";
        return JsonSerializer.Serialize(new { ip });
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
