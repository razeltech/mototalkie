using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MotoTalkie.Windows;

/// <summary>
/// Portrait-proportioned desktop host window hosting the MotoTalkie PWA in WebView2.
/// </summary>
public sealed class MainForm : Form
{
    private const string VirtualHost = "app.mototalkie.local";
    private const string BridgeInitScript = """
        (() => {
          if (window.__ride) return;
          const host = () => window.chrome?.webview?.hostObjects?.ride;
          window.__ride = {
            advertise: async ({ code } = {}) => {
              const r = host();
              if (r) await r.Advertise(String(code || ""));
            },
            find: async () => {
              const r = host();
              if (!r) return {};
              const raw = await r.Find();
              return JSON.parse(raw || "{}");
            },
            getJoinUrl: async (code) => {
              const r = host();
              return r ? await r.GetJoinUrl(String(code || "")) : "";
            },
            getLanIp: async () => {
              const r = host();
              return r ? await r.GetLanIp() : "";
            },
            start: async () => {
              const r = host();
              if (r) await r.Start();
            },
            stop: async () => {
              const r = host();
              if (r) await r.Stop();
            }
          };
          window.__hubUrl = "ws://127.0.0.1:8765";
          window.__advertise = (code) => window.__ride.advertise({ code });
          const rInit = host();
          if (rInit && rInit.GetJoinUrl) {
            Promise.resolve(rInit.GetJoinUrl("")).then(u => {
              if (u) window.__joinBaseUrl = u.replace(/\/$/, "");
            }).catch(() => {});
          }
        })();
        """;

    private readonly HubServer _hub = new(8765);
    private readonly BeaconDiscovery _discovery = new();
    private readonly LanNetwork _lan = new();
    private readonly RideBridge _bridge;
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };

    public MainForm()
    {
        _bridge = new RideBridge(_discovery, _lan, 8765);

        Text = "MotoTalkie — Tactical Radio Intercom";
        Width = 460;
        Height = 820;
        MinimumSize = new Size(380, 660);
        StartPosition = FormStartPosition.CenterScreen;
        try
        {
            var exePath = Environment.ProcessPath ?? Application.ExecutablePath;
            if (!string.IsNullOrEmpty(exePath))
            {
                Icon = Icon.ExtractAssociatedIcon(exePath);
            }
        }
        catch { }
        Controls.Add(_webView);

        Load += OnFormLoadAsync;
        FormClosed += OnFormClosed;
    }

    private async void OnFormLoadAsync(object? sender, EventArgs e)
    {
        try
        {
            _hub.Start();
            _discovery.StartAdvertisingLoop();
            _lan.StartMdnsResponder();

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            if (!Directory.Exists(wwwroot) || !File.Exists(Path.Combine(wwwroot, "index.html")))
            {
                MessageBox.Show(
                    "PWA bundle missing in wwwroot/. Run scripts/sync-pwa.ps1 before building.",
                    "MotoTalkie",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );
                return;
            }

            var userDataDir = Path.Combine(AppContext.BaseDirectory, "WebView2Data");
            var envOptions = new CoreWebView2EnvironmentOptions(
                "--disable-features=LocalNetworkAccessChecks,BlockInsecurePrivateNetworkRequests"
            );
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir, envOptions).ConfigureAwait(true);
            await _webView.EnsureCoreWebView2Async(env).ConfigureAwait(true);

            var core = _webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;

            core.PermissionRequested += (_, args) =>
            {
                if (args.PermissionKind is CoreWebView2PermissionKind.Microphone
                    or CoreWebView2PermissionKind.Camera)
                {
                    args.State = CoreWebView2PermissionState.Allow;
                }
            };

            core.SetVirtualHostNameToFolderMapping(
                VirtualHost,
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow
            );
            core.AddHostObjectToScript("ride", _bridge);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeInitScript).ConfigureAwait(true);

            _webView.Source = new Uri($"https://{VirtualHost}/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Failed to initialize MotoTalkie desktop runtime:\n{ex.Message}",
                "MotoTalkie Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error
            );
        }
    }

    private void OnFormClosed(object? sender, FormClosedEventArgs e)
    {
        ShutdownRuntime();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ShutdownRuntime();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }

    private void ShutdownRuntime()
    {
        try { _bridge.Stop(); } catch { }
        try { _lan.Dispose(); } catch { }
        try { _discovery.Dispose(); } catch { }
        try { _hub.Dispose(); } catch { }
    }
}
