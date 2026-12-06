using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TBT5Star.Pages
{
    public class IndexModel(TBT5StarCollector collector, Usb4Diagnostics usb4, PowerDeliveryMonitor? power = null) : PageModel
    {
        public UsbReport Report { get; private set; } = null!;

        /// <summary>Each USB4 dock or device and its link: from the device tree, plus the driver's details when readable.</summary>
        public IReadOnlyList<(UsbDevice Router, Usb4Link? Details)> Usb4Links { get; private set; } = [];

        /// <summary>True when the driver's details can be read (running as administrator).</summary>
        public bool Usb4DetailsAvailable => usb4.Available;

        public string? Usb4DetailsError => usb4.Error;

        /// <summary>Monitors plugged into each dock, by its instance id (see <see cref="Displays.MatchToDocks"/>).</summary>
        public Dictionary<string, List<DisplayMonitor>> DisplaysByDock { get; private set; } = [];

        /// <summary>What a PCIe tunnel through the first USB4 dock can carry (as the Topology page caps tunneled devices).</summary>
        public LinkSpeed? TunnelCap { get; private set; }

        /// <summary>The PC's batteries and whether it's on external power: readable by anyone.</summary>
        public BatteryState? Battery { get; private set; }

        /// <summary>USB-C power events are being received (administrator).</summary>
        public DateTime? PowerListeningSince => power?.ListeningSince;

        public string? PowerError => power?.Error;

        /// <summary>Windows' USB Connector Manager is loaded: there is a USB-C port whose power Windows can report.</summary>
        public bool WindowsManagesUsbC => PowerDeliveryMonitor.WindowsManagesUsbC;

        public IReadOnlyList<UsbCConnector> UsbCConnectors => power?.State.Connectors ?? [];

        public IReadOnlyList<ChargeInput> OtherChargeInputs => power?.State.OtherChargeInputs ?? [];

        public IReadOnlyList<UsbCPowerEvent> PowerEvents => power?.State.Events ?? [];

        public async Task OnGetAsync(CancellationToken cancel)
        {
            // The device tree is cheap to walk, so take a fresh snapshot on every visit.
            Report = collector.Collect();
            Battery = BatteryState.Read();

            List<UsbDevice> routers = Walk(Report.Controllers.Where(c => c.Generation == UsbGeneration.Usb4).SelectMany(c => c.Devices))
                .Where(d => d.Kind == "USB4 / Thunderbolt router")
                .ToList();
            if (routers.Count == 0)
            {
                return;
            }

            TunnelCap = routers.Select(r => r.Link).FirstOrDefault(l => l is not null) is { } dockLink ? LinkSpeeds.TunnelOver(dockLink) : null;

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

    /// <summary>
    /// What <c>_UsbDeviceTree</c> draws: <paramref name="Devices"/>, hanging off a link of <paramref name="ParentBits"/>
    /// (passed down to plumbing with no link of its own, such as a root hub or one function of a device).
    /// </summary>
    /// <param name="Tunneled">Reached through a PCIe tunnel over USB4: the arrows are dashed.</param>
    /// <param name="TunnelCap">What that tunnel can carry: a PCIe link behind it is no faster.</param>
    public sealed record DeviceTree(IReadOnlyList<UsbDevice> Devices, double? ParentBits, bool Tunneled = false, LinkSpeed? TunnelCap = null)
    {
        /// <summary>The link into <paramref name="device"/>, capped by the tunnel, as the Topology page works it out.</summary>
        public LinkSpeed? LinkOf(UsbDevice device) =>
            Tunneled && device.Link is { } own && own.Label.StartsWith("PCIe", StringComparison.Ordinal)
                ? LinkSpeed.Min(own, TunnelCap)
                : device.Link;

        public double? BitsOf(UsbDevice device) =>
            LinkOf(device)?.BytesPerSecond * 8 ?? (device.IsPassThrough ? ParentBits : null);

        /// <summary>The colour of the arrow into <paramref name="device"/>: a topo-speed-N class suffix.</summary>
        public string TierOf(UsbDevice device) => LinkSpeeds.SpeedTier(BitsOf(device));

        public DeviceTree Below(UsbDevice device) => this with { Devices = device.Children, ParentBits = BitsOf(device) };
    }
}
