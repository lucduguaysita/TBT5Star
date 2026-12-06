namespace TBT5Star
{
    public enum UsbGeneration
    {
        Usb1 = 1,
        Usb2 = 2,
        Usb3 = 3,
        Usb4 = 4,
    }

    /// <summary>A physical device (hub, router, peripheral, bridge...) in the USB / USB4 topology.</summary>
    /// <param name="Kind">What sort of node this is: "Hub", "Root hub", "Multi-function device", "Device"...</param>
    /// <param name="Roles">What it does, gathered from its hidden functions: "keyboard", "audio", "storage"...</param>
    /// <param name="Category">Best guess at what the device is, for picking an icon.</param>
    /// <param name="Meters">Byte counters this node exposes (a disk or a network adapter), if any.</param>
    /// <param name="Link">The link it is connected with (USB speed, PCIe lanes, USB4 version), when known.</param>
    /// <param name="WindowsName">Windows' own name, when <paramref name="Name"/> was looked up in the ID databases instead.</param>
    /// <param name="Problem">Windows' problem code ("Code 43"); 0 when the device works.</param>
    /// <param name="ContainerId">Windows' ContainerId, shared by the parts of one physical device; null for the computer's own.</param>
    public sealed record UsbDevice(
        string Kind,
        string Name,
        string InstanceId,
        IReadOnlyList<string> Roles,
        IReadOnlyList<UsbDevice> Children,
        DeviceCategory Category,
        IReadOnlyList<MeterSource> Meters,
        LinkSpeed? Link = null,
        string? WindowsName = null,
        int Problem = 0,
        Guid? ContainerId = null)
    {
        /// <summary>One function of a multi-function device (instance id contains <c>&amp;MI_xx</c>).</summary>
        public bool IsInterface => InstanceId.Contains("&MI_", StringComparison.OrdinalIgnoreCase);

        /// <summary>Infrastructure that exists inside every computer and adds nothing to a topology picture.</summary>
        public bool IsPassThrough =>
            Kind is "Root hub" or "USB4 root router" or "PCIe bridge"
            || IsInterface
            || InstanceId.StartsWith(@"USBSTOR\", StringComparison.OrdinalIgnoreCase)
            || InstanceId.StartsWith(@"SCSI\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A USB host controller or a USB4 / Thunderbolt host router, with what hangs off it.</summary>
    /// <param name="IsTunneled">True when the controller itself sits in a dock or device reached over a PCIe tunnel.</param>
    /// <param name="Usb4HostId">For an xHCI that is another function of a USB4 host router's PCI device: that host router.
    /// The USB 3 tunnels to USB4 docks come out of it, so a dock's USB 3 hub is listed here, not under the dock.</param>
    public sealed record UsbController(
        UsbGeneration Generation,
        string Name,
        string InstanceId,
        bool IsTunneled,
        IReadOnlyList<UsbDevice> Devices,
        string? WindowsName = null,
        string? Usb4HostId = null)
    {
        public string Label => LabelFor(Generation);

        public static string LabelFor(UsbGeneration generation) => generation switch
        {
            UsbGeneration.Usb1 => "USB 1.x controller",
            UsbGeneration.Usb2 => "USB 2.0 controller",
            UsbGeneration.Usb3 => "USB 3.x controller",
            UsbGeneration.Usb4 => "USB4 / Thunderbolt host router",
            _ => "USB controller",
        };
    }

    /// <param name="TunneledPcieDevices">Top-most external PCIe devices, reached through USB4 / Thunderbolt tunnels.</param>
    /// <param name="Error">Set when the device tree could not be read; the lists are then empty.</param>
    public sealed record UsbReport(
        IReadOnlyList<UsbController> Controllers,
        IReadOnlyList<UsbDevice> TunneledPcieDevices,
        DateTimeOffset CollectedAt,
        string? Error);
}
