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
    private readonly Panel _splashPanel = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(242, 242, 247) };

    public MainForm()
    {
        _bridge = new RideBridge(_discovery, _lan, 8765);

        Text = "MotoTalkie — Tactical Radio Intercom";
        BackColor = Color.FromArgb(242, 242, 247);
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

        BuildSplashOverlay();
        Controls.Add(_webView);
        Controls.Add(_splashPanel);
        _splashPanel.BringToFront();

        Load += OnFormLoadAsync;
        FormClosed += OnFormClosed;
    }

    private void BuildSplashOverlay()
    {
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Color.Transparent
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58F));

        Image? splashImg = null;
        if (EmbeddedAssets.TryRead("/icon-192.png", out var pngBytes, out _))
        {
            try
            {
                using var ms = new MemoryStream(pngBytes);
                splashImg = Image.FromStream(ms);
            }
            catch { }
        }

        var pic = new PictureBox
        {
            Size = new Size(76, 76),
            SizeMode = PictureBoxSizeMode.Zoom,
            Anchor = AnchorStyles.None,
            Image = splashImg
        };
        var title = new Label
        {
            Text = "MotoTalkie",
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Font = new Font("Segoe UI", 18F, FontStyle.Bold),
            ForeColor = Color.FromArgb(28, 28, 30),
            Margin = new Padding(0, 12, 0, 2)
        };
        var sub = new Label
        {
            Text = "GROUP RADIO INTERCOM",
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold),
            ForeColor = Color.FromArgb(108, 108, 112)
        };

        layout.Controls.Add(pic, 0, 1);
        layout.Controls.Add(title, 0, 2);
        layout.Controls.Add(sub, 0, 3);
        _splashPanel.Controls.Add(layout);
    }

    private async void OnFormLoadAsync(object? sender, EventArgs e)
    {
        try
        {
            _hub.Start();
            _discovery.StartAdvertisingLoop();
            _lan.StartMdnsResponder();

            if (!EmbeddedAssets.TryRead("/index.html", out _, out _))
            {
                MessageBox.Show(
                    "Embedded PWA bundle missing. Run scripts/sync-pwa.ps1 before building.",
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

            core.AddWebResourceRequestedFilter($"https://{VirtualHost}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, args) =>
            {
                if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri)) return;
                if (!string.Equals(uri.Host, VirtualHost, StringComparison.OrdinalIgnoreCase)) return;

                if (EmbeddedAssets.TryRead(uri.AbsolutePath, out var bytes, out var mime))
                {
                    var ms = new MemoryStream(bytes);
                    args.Response = core.Environment.CreateWebResourceResponse(
                        ms, 200, "OK", $"Content-Type: {mime}\r\nCache-Control: no-cache");
                }
                else
                {
                    var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Not Found"));
                    args.Response = core.Environment.CreateWebResourceResponse(ms, 404, "Not Found", "Content-Type: text/plain");
                }
            };
            core.NavigationCompleted += (_, _) =>
            {
                if (!_splashPanel.IsDisposed && _splashPanel.Visible)
                {
                    _splashPanel.Visible = false;
                }
            };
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
