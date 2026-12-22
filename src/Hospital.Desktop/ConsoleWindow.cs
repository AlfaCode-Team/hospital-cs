using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Hospital.Desktop
{
    /// <summary>
    /// The window: the node's console, and nothing of a browser around it.
    /// </summary>
    internal sealed class ConsoleWindow : Form
    {
        private const string ProductTitle = "HKM Hospital";

        private readonly Uri _console;
        private readonly WebView2 _view;
        private readonly Timer _retry;

        /// <summary>True while the "starting" page is up instead of the console.</summary>
        private bool _waiting;

        public ConsoleWindow(Uri console)
        {
            _console = console;

            Text = ProductTitle;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1280, 800);
            MinimumSize = new Size(900, 600);
            WindowState = FormWindowState.Maximized;
            BackColor = Color.White;

            _view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };
            Controls.Add(_view);

            // THE SERVICE MAY STILL BE STARTING when somebody double-clicks the
            // icon right after switching the PC on. Asking again every three
            // seconds turns that into a short wait instead of an error page.
            _retry = new Timer { Interval = 3000 };
            _retry.Tick += async (sender, args) => await TryConsoleAsync();
        }

        protected override async void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            try
            {
                // NOT BESIDE THE EXE. WebView2 keeps its profile - cookies, the
                // session, the cache - next to the program unless told otherwise,
                // and Program Files is read-only to the person running this, so
                // the default fails on every installed copy. One profile per
                // Windows account, under that account's own AppData.
                var profile = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HKM Hospital",
                    "Console");

                var environment = await CoreWebView2Environment.CreateAsync(null, profile);
                await _view.EnsureCoreWebView2Async(environment);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                OpenInBrowserInstead(
                    "This computer does not have the Microsoft Edge WebView2 Runtime, which the "
                    + "Hospital console window needs. The console will open in your web browser "
                    + "instead.\n\nTo get the window, install the runtime from "
                    + "https://go.microsoft.com/fwlink/p/?LinkId=2124703 and open the console again.");
                return;
            }

            var core = _view.CoreWebView2;

            // An application, not a browser: no developer tools, no status bar
            // with addresses in it. Right-click stays, because it is how most
            // people copy a patient number into something else.
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = true;

            core.DocumentTitleChanged += (sender, args) =>
            {
                var title = core.DocumentTitle;
                Text = string.IsNullOrWhiteSpace(title) || _waiting ? ProductTitle : title;
            };

            // THE CONSOLE STAYS IN THE WINDOW; EVERYTHING ELSE GOES TO THE
            // BROWSER. A link to a supplier's website or a help page opening
            // inside this window would leave the person with no address bar and
            // no way back to the console but Back.
            core.NewWindowRequested += (sender, args) =>
            {
                args.Handled = true;
                OpenExternally(args.Uri);
            };

            core.NavigationStarting += (sender, args) =>
            {
                if (!_waiting && IsExternal(args.Uri))
                {
                    args.Cancel = true;
                    OpenExternally(args.Uri);
                }
            };

            core.NavigationCompleted += (sender, args) =>
            {
                if (_waiting || args.IsSuccess)
                {
                    return;
                }

                // The service stopped under an open window, or the page could not
                // be reached at all: say so, and keep trying.
                if (args.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionAborted
                    || args.WebErrorStatus == CoreWebView2WebErrorStatus.ConnectionReset
                    || args.WebErrorStatus == CoreWebView2WebErrorStatus.CannotConnect
                    || args.WebErrorStatus == CoreWebView2WebErrorStatus.Disconnected
                    || args.WebErrorStatus == CoreWebView2WebErrorStatus.HostNameNotResolved
                    || args.WebErrorStatus == CoreWebView2WebErrorStatus.Timeout)
                {
                    ShowWaiting();
                }
            };

            await TryConsoleAsync();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _retry.Stop();
            _retry.Dispose();
            base.OnFormClosed(e);
        }

        /// <summary>Open the console if the service answers; otherwise show the waiting page.</summary>
        private async Task TryConsoleAsync()
        {
            if (await AnswersAsync(_console))
            {
                _retry.Stop();
                _waiting = false;
                _view.CoreWebView2.Navigate(_console.AbsoluteUri);
                return;
            }

            ShowWaiting();
        }

        private void ShowWaiting()
        {
            if (!_waiting)
            {
                _waiting = true;
                Text = ProductTitle;
                _view.CoreWebView2.NavigateToString(WaitingPage(_console));
            }

            _retry.Start();
        }

        /// <summary>Does anything answer HTTP at the console's address?</summary>
        private static Task<bool> AnswersAsync(Uri console) =>
            Task.Run(() =>
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(console);
                    request.Method = "GET";
                    request.Timeout = 2500;
                    request.AllowAutoRedirect = false;

                    using (request.GetResponse())
                    {
                        return true;
                    }
                }
                catch (WebException exception) when (exception.Response != null)
                {
                    // ANY STATUS IS AN ANSWER. A 302 to the sign-in page or a 503
                    // from a node that is up but unpaired still means the service
                    // is there, and the console page says what is wrong far better
                    // than this window could.
                    exception.Response.Dispose();
                    return true;
                }
                catch (WebException)
                {
                    return false;
                }
            });

        private bool IsExternal(string address) =>
            Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !(string.Equals(uri.Host, _console.Host, StringComparison.OrdinalIgnoreCase)
                 && uri.Port == _console.Port);

        private static void OpenExternally(string address)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto))
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
        }

        private void OpenInBrowserInstead(string message)
        {
            MessageBox.Show(this, message, ProductTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            OpenExternally(_console.AbsoluteUri);
            Close();
        }

        private static string WaitingPage(Uri console) =>
            "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>" + ProductTitle + "</title>"
            + "<style>"
            + "html,body{height:100%;margin:0;font-family:'Segoe UI',system-ui,sans-serif;color:#1f2933;background:#f5f7fa}"
            + "main{height:100%;display:flex;flex-direction:column;align-items:center;justify-content:center;text-align:center;padding:0 2rem}"
            + "h1{font-size:1.5rem;font-weight:600;margin:0 0 .75rem}"
            + "p{max-width:34rem;line-height:1.5;margin:.25rem 0;color:#52606d}"
            + ".spin{width:2.25rem;height:2.25rem;border:3px solid #d9e2ec;border-top-color:#2f80ed;border-radius:50%;"
            + "animation:s 1s linear infinite;margin-bottom:1.5rem}@keyframes s{to{transform:rotate(360deg)}}"
            + "code{background:#e4e7eb;border-radius:4px;padding:.1rem .35rem}"
            + "</style></head><body><main><div class=\"spin\"></div>"
            + "<h1>Waiting for the hospital service</h1>"
            + "<p>The console opens by itself as soon as the service answers. This usually takes a few "
            + "seconds after the computer starts.</p>"
            + "<p>If it stays on this page, the service may be stopped: restart the computer, or ask whoever "
            + "looks after it to start the <b>HKM Hospital</b> service.</p>"
            + "<p>Looking at <code>" + WebUtility.HtmlEncode(console.AbsoluteUri) + "</code></p>"
            + "</main></body></html>";
    }
}
