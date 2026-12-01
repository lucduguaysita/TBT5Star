using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TBT5Star.Pages
{
    public class TopologyModel(TBT5StarCollector collector, Usb4Diagnostics usb4) : PageModel
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        public UsbReport Report { get; private set; } = null!;

        /// <summary>The star topology as JSON, for topology.js to lay out and draw.</summary>
        public string TopologyJson { get; private set; } = "null";

        /// <summary>USB4 docks or devices are connected, but their cables can't be identified without administrator rights.</summary>
        public bool CablesNeedAdmin { get; private set; }

        public async Task OnGetAsync(CancellationToken cancel)
        {
            Report = collector.Collect();
            if (Report.Error is null)
            {
                TopologyNode topology = await BuildAsync(Report, cancel);
                // The default encoder escapes '<', so this is safe inside a <script> block.
                TopologyJson = JsonSerializer.Serialize(topology, JsonOptions);
                CablesNeedAdmin = !usb4.Available && HasUsb4Devices(topology);
            }
        }

        /// <summary>"Topology?handler=Data": a fresh snapshot, for redrawing after a device arrives or leaves.</summary>
        public async Task<IActionResult> OnGetDataAsync(CancellationToken cancel)
        {
            UsbReport report = collector.Collect();
            return new JsonResult(new
            {
                report.Error,
                CollectedAt = report.CollectedAt.ToString("HH:mm:ss"),
                Topology = report.Error is null ? await BuildAsync(report, cancel) : null,
            }, JsonOptions);
        }

        private async Task<TopologyNode> BuildAsync(UsbReport report, CancellationToken cancel)
        {
            TopologyNode topology = UsbTopology.Build(report, Environment.MachineName);
            // Identified cables come from the USB4 driver, readable only as administrator; only worth the trace
            // (under a second) when there is a USB4 dock or device to ask about.
            if (usb4.Available && HasUsb4Devices(topology) && await usb4.GetLinksAsync(cancel) is { } links)
            {
                UsbTopology.AttachCables(topology, links);
            }
            return topology;
        }

        private static bool HasUsb4Devices(TopologyNode topology) =>
            UsbTopology.Descendants(topology).Any(d => d.Node.Id.StartsWith(@"USB4\", StringComparison.OrdinalIgnoreCase));
    }
}
