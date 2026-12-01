using TBT5Star;

// "dotnet run -- --collect" prints the USB report to the console instead of starting the web app.
if (args.Contains("--collect", StringComparer.OrdinalIgnoreCase))
{
    UsbReport report = new TBT5StarCollector().Collect();
    TBT5StarCollector.WriteText(report, report.Error is null ? Console.Out : Console.Error);
    return report.Error is null ? 0 : 1;
}

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();
builder.Services.AddSingleton<TBT5StarCollector>();
builder.Services.AddSingleton<ThroughputMonitor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ThroughputMonitor>());

var app = builder.Build();

// Configure the HTTP request pipeline.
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

app.Run();
return 0;
