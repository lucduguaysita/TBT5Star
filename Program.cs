using System.Runtime.InteropServices;

namespace TBT5Star
{
    internal static partial class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                return Run(args);
            }
            catch (Exception ex)
            {
                // A WinExe has no console to print to: say what went wrong in a dialog.
                System.Windows.Forms.MessageBox.Show(
                    $"TBT5Star could not start or stopped unexpectedly.\n\n{ex.Message}", "TBT5Star",
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
                return 1;
            }
        }

        private static int Run(string[] args)
        {
            // "TBT5Star --collect" prints the USB report to the console instead of opening the window.
            if (args.Contains("--collect", StringComparer.OrdinalIgnoreCase))
            {
                AttachConsole(AttachParentProcess); // WinExe has no console of its own
                UsbReport report = new TBT5StarCollector().Collect();
                TBT5StarCollector.WriteText(report, report.Error is null ? Console.Out : Console.Error);
                return report.Error is null ? 0 : 1;
            }

            // "TBT5Star --usb4" prints the USB4 driver's link and cable details (administrator only);
            // "--usb4=trace.etl" reads them from a saved trace instead.
            if (args.FirstOrDefault(a => a.Equals("--usb4", StringComparison.OrdinalIgnoreCase)
                    || a.StartsWith("--usb4=", StringComparison.OrdinalIgnoreCase)) is { } usb4Arg)
            {
                AttachConsole(AttachParentProcess);
                return PrintUsb4Links(usb4Arg.Contains('=') ? usb4Arg[(usb4Arg.IndexOf('=') + 1)..] : null);
            }

            // "TBT5Star --pd" listens to the USB-C power events while devices are plugged in (administrator only);
            // "--pd=trace.etl" reads them from a saved trace instead.
            if (args.FirstOrDefault(a => a.Equals("--pd", StringComparison.OrdinalIgnoreCase)
                    || a.StartsWith("--pd=", StringComparison.OrdinalIgnoreCase)) is { } pdArg)
            {
                AttachConsole(AttachParentProcess);
                return PrintUsbCPower(pdArg.Contains('=') ? pdArg[(pdArg.IndexOf('=') + 1)..] : null);
            }

            // "TBT5Star --admin", or "Always start as administrator" from the menu bar: relaunch through the UAC
            // prompt before anything starts. If the prompt is declined, carry on without administrator rights.
            bool wantAdmin = args.Contains("--admin", StringComparer.OrdinalIgnoreCase) || AppSettings.Current.AlwaysRunAsAdmin;
            if (wantAdmin && !Elevation.IsElevated && Elevation.TryRelaunchElevated(args, page: null, replaceThisProcess: false))
            {
                return 0;
            }
            Elevation.WaitForReplacedProcess(args); // after "Restart as administrator", let the old window close first

            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);

            WebApplication app = BuildWebApp(args);
            app.StartAsync().GetAwaiter().GetResult();
            try
            {
                Uri address = new(app.Urls.First()); // the real port, now that Kestrel is listening
                // "TBT5Star --page=/Topology" opens on that page instead of the device list.
                string? page = args.FirstOrDefault(a => a.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))?["--page=".Length..];
                System.Windows.Forms.Application.Run(new MainForm(address, page is null ? address : new Uri(address, page), args));
            }
            finally
            {
                app.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                ((IDisposable)app).Dispose();
            }
            return 0;
        }

        private static WebApplication BuildWebApp(string[] args)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args,
                // Find wwwroot and appsettings next to the exe, whatever folder it was started from.
                ContentRootPath = AppContext.BaseDirectory,
            });

            // Only this process's window talks to the server: loopback, with a free port picked by the OS.
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            // Serve wwwroot from the project when run from a build (any environment); a no-op once published.
            builder.WebHost.UseStaticWebAssets();

            builder.Services.AddRazorPages();
            builder.Services.AddSingleton<TBT5StarCollector>();
            builder.Services.AddSingleton<Usb4Diagnostics>();
            builder.Services.AddSingleton<PowerDeliveryMonitor>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PowerDeliveryMonitor>());
            builder.Services.AddSingleton<ThroughputMonitor>();
            builder.Services.AddSingleton<LiveEvents>();
            builder.Services.AddSingleton<DeviceWatcher>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<DeviceWatcher>());
            builder.Services.AddSingleton<DeviceLog>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<DeviceLog>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<ThroughputMonitor>());

            var app = builder.Build();

            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Error");
            }

            app.UseRouting();
            app.UseAuthorization();

            app.MapStaticAssets();
            app.MapRazorPages()
               .WithStaticAssets();

            // Live throughput for the Throughput and Topology pages; polling it is what keeps the sampler running.
            app.MapGet("/api/throughput", (ThroughputMonitor monitor) => monitor.Snapshot());

            // Server-sent events: "devices" each time a USB device arrives or leaves, "log" for each new device log entry.
#if DEBUG
            app.MapPost("/api/devices/simulate-change", (DeviceWatcher watcher) => watcher.SimulateChange());
            app.MapPost("/api/log/simulate", (DeviceLog log) => log.Simulate());
#endif

            // Written by hand so the headers go out at once (the page knows it's connected) and a comment
            // every 30 s keeps the connection from looking idle.
            app.MapGet("/api/log", (DeviceLog log) => log.Entries());

            app.MapGet("/api/devices/events", async (LiveEvents live, IHostApplicationLifetime lifetime, HttpContext http) =>
            {
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
                http.Response.Headers.ContentType = "text/event-stream";
                http.Response.Headers.CacheControl = "no-cache";
                await using var changes = live.Subscribe(stop.Token).GetAsyncEnumerator(stop.Token);
                Task<bool> next = changes.MoveNextAsync().AsTask();
                try
                {
                    await http.Response.WriteAsync(": connected\n\n", stop.Token);
                    await http.Response.Body.FlushAsync(stop.Token);

                    while (true)
                    {
                        using CancellationTokenSource keepAliveTimer = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                        Task keepAlive = Task.Delay(TimeSpan.FromSeconds(30), keepAliveTimer.Token);
                        if (await Task.WhenAny(next, keepAlive) == next)
                        {
                            await keepAliveTimer.CancelAsync(); // don't leave a timer pending for every event
                            if (!await next)
                            {
                                break;
                            }

                            await http.Response.WriteAsync($"event: {changes.Current.Type}\ndata: {changes.Current.Data}\n\n", stop.Token);
                            next = changes.MoveNextAsync().AsTask();
                        }
                        else
                        {
                            await http.Response.WriteAsync(": keep-alive\n\n", stop.Token);
                        }

                        await http.Response.Body.FlushAsync(stop.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    // page closed or app shutting down
                }
                finally
                {
                    // Disposing an async iterator while its MoveNextAsync is still pending throws NotSupportedException,
                    // so let the pending read finish (cancelled) before the enumerator is disposed.
                    await stop.CancelAsync();
                    try
                    {
                        await next;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            });

            return app;
        }

        private static int PrintUsb4Links(string? traceFile)
        {
            IReadOnlyList<Usb4Link>? links;
            if (traceFile is not null)
            {
                try
                {
                    links = Usb4Diagnostics.ReadTraceFile(traceFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Could not read the trace file: {ex.Message}");
                    return 1;
                }
            }
            else
            {
                var diagnostics = new Usb4Diagnostics(Microsoft.Extensions.Logging.Abstractions.NullLogger<Usb4Diagnostics>.Instance);
                if (!diagnostics.Available)
                {
                    Console.Error.WriteLine("The USB4 driver's details need administrator rights: run this from an elevated prompt.");
                    return 2;
                }

                links = diagnostics.GetLinksAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (links is null)
                {
                    Console.Error.WriteLine($"Could not read the USB4 driver's details: {diagnostics.Error}");
                    return 1;
                }
            }

            Console.WriteLine();
            if (links.Count == 0)
            {
                Console.WriteLine("No USB4 / Thunderbolt docks or devices connected.");
            }
            foreach (Usb4Link link in links)
            {
                Console.WriteLine(link.Name.Length > 0 ? link.Name : link.InstanceId);
                foreach (string line in link.Description.Split('\n'))
                {
                    Console.WriteLine($"  {line}");
                }
                if (link.CableStatus is { } cable)
                {
                    Console.WriteLine("  As this device's USB-C controller reported it:");
                    foreach (var (label, value) in cable.Facts)
                    {
                        Console.WriteLine($"    {label}: {value}");
                    }
                }
                if (link.FirmwareVersion is not null)
                {
                    Console.WriteLine($"  Firmware: {link.FirmwareVersion}");
                }
                Console.WriteLine($"  {link.InstanceId}");
                Console.WriteLine();
            }

            // The monitors, and which dock each was matched to. With a saved trace, the monitors are this PC's
            // current ones, which may not be those of the PC the trace came from.
            IReadOnlyList<DisplayMonitor> monitors = Displays.Read();
            UsbReport report = new TBT5StarCollector().Collect();
            Dictionary<string, List<DisplayMonitor>> byDock = Displays.MatchToDocks(monitors, links, Pages.TopologyModel.Usb4HostIds(report));
            Console.WriteLine("Monitors");
            foreach (DisplayMonitor m in monitors)
            {
                string? dock = byDock.FirstOrDefault(d => d.Value.Contains(m)).Key;
                string where = dock is null ? "not on a USB4 / Thunderbolt tunnel"
                    : dock == Displays.UnknownDock ? "on a DisplayPort tunnel, dock not known"
                    : $"plugged into {links.FirstOrDefault(l => l.InstanceId == dock)?.Name ?? dock}";
                Console.WriteLine($"  {m.Name}: {m.ModeText}; Windows reports {m.ConnectionText}; graphics vendor 0x{m.AdapterVendorId:X4}; {where}");
                Console.WriteLine($"    {m.InstanceId}");
            }
            return 0;
        }

        private static int PrintUsbCPower(string? traceFile)
        {
            UsbCPowerState state;
            if (traceFile is not null)
            {
                try
                {
                    state = PowerDeliveryMonitor.ReadTraceFile(traceFile);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Could not read the trace file: {ex.Message}");
                    return 1;
                }
            }
            else
            {
                if (!PowerDeliveryMonitor.Available)
                {
                    Console.Error.WriteLine("The USB-C power events need administrator rights: run this from an elevated prompt.");
                    return 2;
                }
                if (!PowerDeliveryMonitor.WindowsManagesUsbC)
                {
                    Console.WriteLine();
                    Console.WriteLine(BatteryState.Read()?.Text ?? "Battery state not available");
                    Console.WriteLine("This PC's USB-C ports aren't managed by Windows (its USB Connector Manager, UcmCx.sys, isn't loaded:");
                    Console.WriteLine("no UCSI or TCPCI device). Their firmware handles USB Power Delivery and tells Windows nothing about it.");
                    return 0;
                }

                using var monitor = new PowerDeliveryMonitor(
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<PowerDeliveryMonitor>.Instance, new LiveEvents());
                monitor.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (monitor.Error is not null)
                {
                    Console.Error.WriteLine($"Could not listen to the USB-C power events: {monitor.Error}");
                    return 1;
                }
                Console.WriteLine("Listening for 60 seconds: unplug and plug back a charger, dock or device now.");
                Thread.Sleep(TimeSpan.FromSeconds(60));
                monitor.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
                state = monitor.State;
            }

            Console.WriteLine();
            Console.WriteLine(BatteryState.Read()?.Text ?? "Battery state not available");
            Console.WriteLine();
            foreach (string line in UsbCPowerText.Describe(state))
            {
                Console.WriteLine(line);
            }
            Console.WriteLine();
            Console.WriteLine("Events, oldest first:");
            foreach (UsbCPowerEvent e in state.Events.Reverse())
            {
                Console.WriteLine($"  {e.Time:HH:mm:ss.fff} {e.Name}: {e.Fields}");
            }
            return 0;
        }

        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachConsole(int processId);
    }
}
