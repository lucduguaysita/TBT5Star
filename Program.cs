using System.Runtime.InteropServices;

namespace TBT5Star
{
    internal static partial class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // "TBT5Star --collect" prints the USB report to the console instead of opening the window.
            if (args.Contains("--collect", StringComparer.OrdinalIgnoreCase))
            {
                AttachConsole(AttachParentProcess); // WinExe has no console of its own
                UsbReport report = new TBT5StarCollector().Collect();
                TBT5StarCollector.WriteText(report, report.Error is null ? Console.Out : Console.Error);
                return report.Error is null ? 0 : 1;
            }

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
                System.Windows.Forms.Application.Run(new MainForm(address, page is null ? address : new Uri(address, page)));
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
                        if (await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(30), stop.Token)) == next)
                        {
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
            });

            return app;
        }

        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AttachConsole(int processId);
    }
}
