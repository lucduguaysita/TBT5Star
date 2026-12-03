using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace TBT5Star
{
    /// <summary>The app's window: a WebView2 showing the in-process Razor Pages site.</summary>
    internal sealed class MainForm : Form
    {
        private readonly Uri _home;
        private readonly Uri _start;
        private readonly string[] _args;
        private readonly WebView2 _webView = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = SystemColors.Window };

        public MainForm(Uri home, Uri start, string[] args)
        {
            _home = home;
            _start = IsOwn(start) ? start : home;
            _args = args;
            Text = Elevation.IsElevated ? "TBT5Star (Administrator)" : "TBT5Star";
            // Square, as large as comfortably fits the screen: the topology drawing is round, so this shows it whole.
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            int side = (int)(Math.Min(area.Width, area.Height) * 0.92);
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(area.Left + (area.Width - side) / 2, area.Top + (area.Height - side) / 2, side, side);
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            Controls.Add(_webView);
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                CoreWebView2EnvironmentOptions? options = null;
#if DEBUG
                // Debug builds: TBT5STAR_DEVTOOLS_PORT=9333 opens the DevTools protocol, to drive the pages in tests.
                if (Environment.GetEnvironmentVariable("TBT5STAR_DEVTOOLS_PORT") is { Length: > 0 } port)
                {
                    options = new CoreWebView2EnvironmentOptions($"--remote-debugging-port={port}");
                }
#endif
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: FixedRuntimeFolder(),
                    userDataFolder: Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TBT5Star", "WebView2"),
                    options);
                await _webView.EnsureCoreWebView2Async(env);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                MessageBox.Show(this,
                    "TBT5Star needs the Microsoft WebView2 Runtime, which is part of Windows 11 but missing here.\n\n" +
                    "Install the Evergreen runtime from https://developer.microsoft.com/microsoft-edge/webview2/ " +
                    "or put a Fixed Version runtime in a \"WebView2Runtime\" folder next to TBT5Star.exe.",
                    "TBT5Star", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
                return;
            }

            CoreWebView2 core = _webView.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif
            core.DocumentTitleChanged += (_, _) => Text = Elevation.IsElevated ? $"{core.DocumentTitle} (Administrator)" : core.DocumentTitle;
            // The menu bar's administrator menu talks to the window through WebView2's own message channel,
            // not the local web server, so nothing else on the PC can trigger a restart.
            core.WebMessageReceived += OnWebMessage;
            // Anything that isn't the app itself (or wants a new window) opens in the user's default browser.
            core.NewWindowRequested += (_, args) => { args.Handled = true; OpenExternally(args.Uri); };
            core.NavigationStarting += (_, args) =>
            {
                if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? target) && !IsOwn(target))
                {
                    args.Cancel = true;
                    OpenExternally(args.Uri);
                }
            };
            core.Navigate(_start.AbsoluteUri);
        }

        private bool IsOwn(Uri target) =>
            target.Scheme == "about" || target.Scheme == "data" || Uri.Compare(target, _home,
                UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

        private static void OpenExternally(string uri)
        {
            if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            {
                Elevation.OpenInBrowser(u);
            }
        }

        /// <summary>Messages from site.js: <c>{ type: "restart-admin" }</c> and <c>{ type: "always-admin", value: bool }</c>.</summary>
        private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // Only the app's own pages (not about: or data: ones) may ask for a restart.
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out Uri? source) || source.Scheme != _home.Scheme || !IsOwn(source))
            {
                return;
            }

            string? type;
            bool value = false;
            try
            {
                using JsonDocument message = JsonDocument.Parse(e.WebMessageAsJson);
                type = message.RootElement.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;
                if (message.RootElement.TryGetProperty("value", out JsonElement v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    value = v.GetBoolean();
                }
            }
            catch (JsonException)
            {
                return;
            }

            switch (type)
            {
                case "restart-admin":
                    RestartAsAdmin(source);
                    break;

                case "always-admin":
                    AppSettings.Current.AlwaysRunAsAdmin = value;
                    bool saved = AppSettings.Current.Save();
                    PostAdminState(saved);
                    // Turned on without administrator rights: offer the restart now, as the menu says.
                    if (saved && value && !Elevation.IsElevated)
                    {
                        RestartAsAdmin(source);
                    }
                    break;
            }
        }

        /// <summary>Relaunches elevated on the same page; this window closes once the UAC prompt is accepted.</summary>
        private void RestartAsAdmin(Uri currentPage)
        {
            if (Elevation.IsElevated)
            {
                return;
            }

            if (Elevation.TryRelaunchElevated(_args, currentPage.PathAndQuery, replaceThisProcess: true))
            {
                Close();
            }
            else
            {
                PostAdminState(saved: true); // declined: let the menu settle back
            }
        }

        private void PostAdminState(bool saved) =>
            _webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "admin-state",
                elevated = Elevation.IsElevated,
                always = AppSettings.Current.AlwaysRunAsAdmin,
                saved,
            }));

        /// <summary>A Fixed Version WebView2 runtime shipped next to the exe, if present; null uses the system's Evergreen runtime.</summary>
        private static string? FixedRuntimeFolder()
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "WebView2Runtime");
            return File.Exists(Path.Combine(folder, "msedgewebview2.exe")) ? folder : null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _webView.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
