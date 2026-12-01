using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace TBT5Star
{
    /// <summary>
    /// Running with administrator rights. Everything in TBT5Star works without them; a few diagnostics need them.
    /// Elevation is a relaunch through the UAC prompt: the new, elevated copy waits for this one to exit
    /// (<c>--replaces=pid</c>) so the two never share the WebView2 profile at the same time.
    /// </summary>
    internal static class Elevation
    {
        private const string ReplacesOption = "--replaces=";
        private const string PageOption = "--page=";

        public static bool IsElevated { get; } = CheckElevated();

        private static bool CheckElevated()
        {
            try
            {
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Starts an elevated copy of the app with the same command line (and <paramref name="page"/>, if given),
        /// after a UAC prompt. True if it started; false if the user declined or it failed, and this copy carries on.
        /// </summary>
        public static bool TryRelaunchElevated(IEnumerable<string> args, string? page, bool replaceThisProcess)
        {
            List<string> next = args
                .Where(a => !a.StartsWith(ReplacesOption, StringComparison.OrdinalIgnoreCase)
                         && !(page is not null && a.StartsWith(PageOption, StringComparison.OrdinalIgnoreCase))
                         && !a.Equals("--admin", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (page is not null)
            {
                next.Add(PageOption + page);
            }
            if (replaceThisProcess)
            {
                next.Add(ReplacesOption + Environment.ProcessId);
            }

            var start = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, // needed for the "runas" verb
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
            };
            foreach (string arg in next)
            {
                start.ArgumentList.Add(arg);
            }

            try
            {
                Process.Start(start);
                return true;
            }
            catch (Win32Exception)
            {
                return false; // declined at the UAC prompt (ERROR_CANCELLED), or could not start
            }
        }

        /// <summary>When started by "Restart as administrator", waits (up to 15 s) for the copy being replaced to close.</summary>
        public static void WaitForReplacedProcess(IEnumerable<string> args)
        {
            string? value = args.FirstOrDefault(a => a.StartsWith(ReplacesOption, StringComparison.OrdinalIgnoreCase))?[ReplacesOption.Length..];
            if (!int.TryParse(value, out int pid))
            {
                return;
            }

            try
            {
                using Process previous = Process.GetProcessById(pid);
                previous.WaitForExit(TimeSpan.FromSeconds(15));
            }
            catch (ArgumentException)
            {
                // already gone
            }
            catch (InvalidOperationException)
            {
                // already gone
            }
        }

        /// <summary>
        /// Opens a web address in the user's default browser. From an elevated process, it goes through Explorer,
        /// so the browser is not elevated too.
        /// </summary>
        public static void OpenInBrowser(Uri address)
        {
            if (IsElevated)
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                {
                    ArgumentList = { address.AbsoluteUri },
                    UseShellExecute = false,
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            }
        }
    }
}
