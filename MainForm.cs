using System.Diagnostics;
using System.Drawing;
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
        private readonly WebView2 _webView = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = SystemColors.Window };

        public MainForm(Uri home, Uri start)
        {
            _home = home;
            _start = IsOwn(start) ? start : home;
            Text = "TBT5Star";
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
            core.DocumentTitleChanged += (_, _) => Text = core.DocumentTitle;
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
                Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            }
        }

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
