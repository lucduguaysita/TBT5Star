using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TBT5Star.Pages
{
    public class IndexModel(TBT5StarCollector collector, Usb4Diagnostics usb4) : PageModel
    {
        public UsbReport Report { get; private set; } = null!;

        /// <summary>Each USB4 dock or device and its link: from the device tree, plus the driver's details when readable.</summary>
        public IReadOnlyList<(UsbDevice Router, Usb4Link? Details)> Usb4Links { get; private set; } = [];

        /// <summary>True when the driver's details can be read (running as administrator).</summary>
        public bool Usb4DetailsAvailable => usb4.Available;

        public string? Usb4DetailsError => usb4.Error;

        /// <summary>Monitors plugged into each dock, by its instance id (see <see cref="Displays.MatchToDocks"/>).</summary>
        public Dictionary<string, List<DisplayMonitor>> DisplaysByDock { get; private set; } = [];

        public async Task OnGetAsync(CancellationToken cancel)
        {
            // The device tree is cheap to walk, so take a fresh snapshot on every visit.
            Report = collector.Collect();

            List<UsbDevice> routers = Walk(Report.Controllers.Where(c => c.Generation == UsbGeneration.Usb4).SelectMany(c => c.Devices))
                .Where(d => d.Kind == "USB4 / Thunderbolt router")
                .ToList();
            if (routers.Count == 0)
            {
                return;
            }

            IReadOnlyList<Usb4Link>? details = await usb4.GetLinksAsync(cancel);
            DisplaysByDock = Displays.MatchToDocks(Displays.Read(), details, TopologyModel.Usb4HostIds(Report));
            Usb4Links = routers
                .Select(r => (r, details?.FirstOrDefault(l => string.Equals(l.InstanceId, r.InstanceId, StringComparison.OrdinalIgnoreCase))))
                .ToList();
        }

        public IEnumerable<UsbController> ControllersOf(UsbGeneration generation) =>
            Report.Controllers.Where(c => c.Generation == generation);

        public static int CountDevices(IEnumerable<UsbDevice> devices) =>
            devices.Sum(d => (d.Kind is "Root hub" ? 0 : 1) + CountDevices(d.Children));

        private static IEnumerable<UsbDevice> Walk(IEnumerable<UsbDevice> devices) =>
            devices.SelectMany(d => Walk(d.Children).Prepend(d));
    }
}
