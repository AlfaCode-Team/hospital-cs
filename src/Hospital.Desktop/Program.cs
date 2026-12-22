using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Hospital.Desktop
{
    internal static class Program
    {
        /// <summary>
        /// Where the installer records the settings it wrote; see RememberedSettings
        /// in installer/windows/Package.wxs.
        /// </summary>
        private const string SettingsKey = @"Software\AlfaCode Team\HKM Hospital Node";

        private const int DefaultPort = 8787;

        [STAThread]
        private static void Main(string[] args)
        {
            // ONE WINDOW PER SIGNED-IN WINDOWS USER. A second double-click on the
            // desktop icon brings the open console forward instead of opening a
            // second one - which would be a second session, signed out, on a desk
            // where somebody is already halfway through a bill.
            using (var single = new Mutex(true, @"Local\HKMHospitalConsole", out var first))
            {
                if (!first)
                {
                    BringExistingForward();
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ConsoleWindow(ConsoleAddress(args)));
            }
        }

        /// <summary>
        /// The console this window shows: <c>--url</c> when given, otherwise the
        /// port the installer wrote, otherwise 8787.
        /// </summary>
        /// <remarks>
        /// 127.0.0.1 AND NOT localhost, like the Start-menu link before it: the
        /// node binds loopback by IPv4, and "localhost" can resolve to ::1 first
        /// and fail before it falls back.
        /// </remarks>
        internal static Uri ConsoleAddress(string[] args)
        {
            var given = args
                .SkipWhile(arg => !string.Equals(arg, "--url", StringComparison.OrdinalIgnoreCase))
                .Skip(1)
                .FirstOrDefault();

            if (given != null && Uri.TryCreate(given, UriKind.Absolute, out var url))
            {
                return url;
            }

            var port = DefaultPort;

            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(SettingsKey))
                {
                    if (key?.GetValue("HttpPort") is string text
                        && int.TryParse(text, out var remembered)
                        && remembered > 0 && remembered < 65536)
                    {
                        port = remembered;
                    }
                }
            }
            catch (Exception exception) when (exception is System.Security.SecurityException || exception is UnauthorizedAccessException)
            {
                // Unreadable is the same as unset: the default port.
            }

            return new Uri($"http://127.0.0.1:{port}/");
        }

        private static void BringExistingForward()
        {
            var me = Process.GetCurrentProcess();

            foreach (var other in Process.GetProcessesByName(me.ProcessName))
            {
                if (other.Id == me.Id || other.MainWindowHandle == IntPtr.Zero)
                {
                    continue;
                }

                if (IsIconic(other.MainWindowHandle))
                {
                    ShowWindow(other.MainWindowHandle, SwRestore);
                }

                SetForegroundWindow(other.MainWindowHandle);
                return;
            }
        }

        private const int SwRestore = 9;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
    }
}
