using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TBT5Star
{
    /// <summary>One node of the star picture: the host at the centre, then controllers, then devices.</summary>
    public sealed class TopologyNode
    {
        /// <summary>Windows device instance id ("host" for the computer itself).</summary>
        public required string Id { get; init; }
        public required string Label { get; set; }
        public required string Detail { get; set; }
        public required string Icon { get; init; }

        /// <summary>USB generation of the controller this hangs off (1-4), 0 for the host.</summary>
        public int Gen { get; init; }

        /// <summary>Windows' problem code ("Code 43"); 0 when the device works.</summary>
        public int Problem { get; init; }

        /// <summary>Reached through a PCIe tunnel over USB4 / Thunderbolt.</summary>
        public bool Tunneled { get; init; }

        public List<TopologyNode> Children { get; } = [];

        [JsonIgnore]
        public DeviceCategory Category { get; init; }

        /// <summary>Windows' own name, when <see cref="Label"/> came from the ID databases.</summary>
        [JsonIgnore]
        public string? WindowsName { get; init; }

        /// <summary>Byte counters of this device, including those of the parts folded into it.</summary>
        [JsonIgnore]
        public List<MeterSource> Meters { get; } = [];

        /// <summary>The link this device is connected with: the theoretical ceiling of its throughput.</summary>
        [JsonIgnore]
        public LinkSpeed? Link { get; set; }

        /// <summary>That link in bits/s, for colouring the line to this node; null when unknown.</summary>
        public double? LinkBits => Link?.BytesPerSecond * 8;

        /// <summary>The cable into this node, when Windows' USB4 driver identified it (administrator only).</summary>
        public TopologyCable? Cable { get; set; }

        /// <summary>
        /// A dock or other USB4 / Thunderbolt device, drawn as one box: its router, plus the USB hubs inside it that
        /// Windows lists under the computer's own USB controllers (see <see cref="Paths"/>).
        /// </summary>
        public bool Box { get; set; }

        /// <summary>For a <see cref="Box"/>: the links into it besides the USB4 one, all inside the same cable.</summary>
        public List<DockPath>? Paths { get; set; }

        /// <summary>For a <see cref="Box"/>: what its one cable carries ("PCIe", "USB 3", "DisplayPort"...).</summary>
        public IReadOnlyList<string>? Carries => Box ? UsbTopology.CarriesOf(this) : null;

        /// <summary>"Hub", "USB4 / Thunderbolt router"... (see <see cref="UsbDevice.Kind"/>).</summary>
        [JsonIgnore]
        public string Kind { get; init; } = string.Empty;

        /// <summary>Windows' ContainerId: the same for every part of one physical device.</summary>
        [JsonIgnore]
        public Guid? ContainerId { get; init; }

        /// <summary>A controller: the USB4 host router whose USB 3 tunnels come out of it.</summary>
        [JsonIgnore]
        public string? Usb4HostId { get; init; }
    }

    /// <summary>A link into a dock from one of the computer's USB controllers, through a hub inside the dock.</summary>
    /// <param name="From">The node the link starts from (a controller, usually).</param>
    /// <param name="LinkBits">Its speed in bits/s, for colouring the line; null when unknown.</param>
    /// <param name="Description">What it is, for the hover text.</param>
    public sealed record DockPath(string From, double? LinkBits, string Description);

    /// <summary>An identified cable, for highlighting the line it is and describing it on hover.</summary>
    /// <param name="Description">The link and cable facts, one per line.</param>
    /// <param name="NeedsAttention">The link runs slower than both ends support.</param>
    public sealed record TopologyCable(string Description, bool NeedsAttention);

    /// <summary>
    /// Turns a <see cref="UsbReport"/> into a star topology centred on the host. Plumbing that's
    /// inside every PC (root hubs, PCIe bridges, the interfaces of multi-function devices, the
    /// disk object behind a USB drive) is folded away so each node is something you could hold.
    /// </summary>
    public static partial class UsbTopology
    {
        public const string HostId = "host";

        internal const string Usb4TunnelsNote =
            "Part of the USB4 / Thunderbolt controller, inside this computer: the USB 3 hubs of docks on the USB4 ports\n"
            + "are tunneled through their USB4 cable to this controller. Its paths are drawn as wires inside those cables.\n";

        public static TopologyNode Build(UsbReport report, string hostName)
        {
            TopologyNode host = new()
            {
                Id = HostId,
                Label = hostName,
                Detail = "This computer",
                Icon = DeviceCategory.Computer.IconId(),
                Category = DeviceCategory.Computer,
            };

            Dictionary<string, TopologyNode> byId = new(StringComparer.OrdinalIgnoreCase);

            // Tunneled controllers also appear inside the tunneled PCIe trees, under their dock; draw them there only.
            foreach (UsbController controller in report.Controllers.Where(c => !c.IsTunneled))
            {
                int gen = (int)controller.Generation;
                TopologyNode node = new()
                {
                    Id = controller.InstanceId,
                    // The USB4 host's own xHCI looks like any other USB 3 controller, but what is behind it is in docks.
                    Label = controller.Usb4HostId is null ? controller.Label : $"{controller.Label} (USB4 tunnels)",
                    Detail = (controller.Usb4HostId is null ? string.Empty : Usb4TunnelsNote)
                        + (controller.WindowsName is null
                            ? $"{controller.Name}\n{controller.InstanceId}"
                            : $"Windows: {controller.WindowsName}\n{controller.InstanceId}"),
                    Icon = DeviceCategory.Controller.IconId(),
                    Category = DeviceCategory.Controller,
                    Gen = gen,
                    Usb4HostId = controller.Usb4HostId,
                };
                host.Children.Add(node);
                foreach (UsbDevice device in controller.Devices)
                {
                    Convert(device, gen, tunneled: false, node, byId);
                }
            }

            // Windows lists tunneled PCIe devices under the host's PCIe ports, not under the dock that carries them.
            // Hang them off the first USB4 dock/device found, which is right for the common one-dock setup.
            TopologyNode tunnelParent = FindUsb4DeviceRouter(report, byId)
                ?? host.Children.FirstOrDefault(c => c.Gen == (int)UsbGeneration.Usb4)
                ?? host;

            // What comes through the tunnel can't go faster than the tunnel: cap it by the dock's USB4 link.
            LinkSpeed? tunnelCap = tunnelParent.Link is { } usb4 ? LinkSpeeds.TunnelOver(usb4) : null;
            foreach (UsbDevice device in report.TunneledPcieDevices)
            {
                Convert(device, (int)UsbGeneration.Usb4, tunneled: true, tunnelParent, byId, tunnelCap);
            }

            GatherDocks(host);
            return host;
        }

        /// <summary>
        /// One USB4 / Thunderbolt dock is several devices to Windows: its router under the USB4 host router, its USB 3
        /// hub under the xHCI that carries the host's USB 3 tunnels, the USB 2 half of that hub (USB 2 isn't tunneled:
        /// it has its own wires in the cable) under the chipset's xHCI, and its PCIe devices under the PCIe ports. Each
        /// router becomes a box holding all of them: the hubs inside the dock are folded away, what is plugged into the
        /// dock hangs off the box, and each controller that reaches the dock gets a path into it.
        /// </summary>
        internal static void GatherDocks(TopologyNode host)
        {
            List<TopologyNode> docks = Descendants(host).Select(d => d.Node).Where(n => n.Kind == "USB4 / Thunderbolt router").ToList();
            if (docks.Count == 0)
            {
                return;
            }

            // Which dock each container belongs to: a router Windows put in the same container as its hubs says so itself.
            Dictionary<Guid, TopologyNode> byContainer = [];
            foreach (TopologyNode dock in docks)
            {
                dock.Box = true;
                if (dock.ContainerId is { } id)
                {
                    byContainer.TryAdd(id, dock);
                }
            }

            List<TopologyNode> controllers = host.Children.Where(c => c.Category == DeviceCategory.Controller && c.Gen != (int)UsbGeneration.Usb4).ToList();
            List<(TopologyNode Hub, TopologyNode Parent, TopologyNode Dock)> claimed = [];

            // 1. The USB 3 tunnels: hubs on the xHCI paired with a USB4 host router. Matched by container when the router
            //    shares it; otherwise, when the host router has a single dock, that is the one.
            foreach (TopologyNode controller in controllers.Where(c => c.Usb4HostId is not null))
            {
                TopologyNode? usb4Host = host.Children.FirstOrDefault(c => string.Equals(c.Id, controller.Usb4HostId, StringComparison.OrdinalIgnoreCase));
                List<TopologyNode> direct = usb4Host is null ? [] : TopRouters(usb4Host).ToList();
                List<TopologyNode> hubs = controller.Children.Where(c => c.Kind == "Hub").ToList();
                foreach (TopologyNode hub in hubs)
                {
                    // The guess needs a single hub: a second one could be a plain USB 3 hub in the host's other USB-C port.
                    TopologyNode? dock = hub.ContainerId is { } id && byContainer.TryGetValue(id, out TopologyNode? d) ? d
                        : direct.Count == 1 && hubs.Count == 1 ? direct[0]
                        : null;
                    if (dock is not null)
                    {
                        claimed.Add((hub, controller, dock));
                        if (hub.ContainerId is { } hubId)
                        {
                            byContainer.TryAdd(hubId, dock);
                        }
                    }
                }
            }

            // 2. Every other hub in a dock's container, found from the top: the USB 2 half of the dock's USB 3 hub.
            foreach (TopologyNode controller in controllers)
            {
                foreach ((TopologyNode hub, TopologyNode parent) in HubsFromTheTop(controller, byContainer.ContainsKey))
                {
                    if (!claimed.Any(c => c.Hub == hub))
                    {
                        claimed.Add((hub, parent, byContainer[hub.ContainerId!.Value]));
                    }
                }
            }

            // Take every claimed hub out first: a daisy-chained dock's hub sits behind the first dock's hub, and must
            // not be folded into the first dock with it.
            foreach ((TopologyNode hub, TopologyNode parent, _) in claimed)
            {
                parent.Children.Remove(hub);
            }

            Dictionary<TopologyNode, TopologyNode> foldedInto = [];
            foreach ((TopologyNode hub, _, TopologyNode dock) in claimed)
            {
                FoldInto(dock, hub, foldedInto);
            }

            foreach ((TopologyNode hub, TopologyNode parent, TopologyNode dock) in claimed)
            {
                TopologyNode from = foldedInto.GetValueOrDefault(parent, parent);
                string via = parent.Usb4HostId is not null ? ", tunneled over USB4" : string.Empty;
                dock.Paths ??= [];
                dock.Paths.Add(new DockPath(
                    from.Id,
                    hub.LinkBits,
                    $"{hub.Link?.Label ?? "USB"}{via}\nfrom {from.Label} to {hub.Label}, inside {dock.Label}"));
            }

            foreach (TopologyNode dock in docks.Where(d => d.Paths is not null))
            {
                dock.Detail = $"{dock.Detail}\nAlso reached through: "
                    + string.Join("; ", dock.Paths!.Select(p => p.Description.Split('\n')[0]));
            }

            OrderControllersByDock(host, claimed.Select(c => (c.Parent, c.Dock)));
        }

        // The routers right below a USB4 host router (the root router is folded away): one per port, before any daisy chain.
        private static IEnumerable<TopologyNode> TopRouters(TopologyNode usb4Host) =>
            usb4Host.Children.Where(c => c.Kind == "USB4 / Thunderbolt router");

        // The topmost hub of each wanted container: hubs inside a hub of the same dock are folded with it, but a daisy-
        // chained dock's hub (another container) behind it is wanted too.
        private static IEnumerable<(TopologyNode Hub, TopologyNode Parent)> HubsFromTheTop(
            TopologyNode node, Func<Guid, bool> wanted, Guid? inside = null)
        {
            foreach (TopologyNode child in node.Children)
            {
                Guid? within = inside;
                if (child.Kind == "Hub" && child.ContainerId is { } id && id != inside && wanted(id))
                {
                    yield return (child, node);
                    within = id;
                }

                foreach ((TopologyNode, TopologyNode) inner in HubsFromTheTop(child, wanted, within))
                {
                    yield return inner;
                }
            }
        }

        // Puts what hangs off a hub inside the dock onto the dock itself. Hubs that are part of the dock too (same
        // container) are folded the same way; the dock's own "docking station" identity device names the box.
        private static void FoldInto(TopologyNode dock, TopologyNode hub, Dictionary<TopologyNode, TopologyNode> foldedInto)
        {
            foldedInto[hub] = dock;
            dock.Meters.AddRange(hub.Meters);
            foreach (TopologyNode child in hub.Children)
            {
                bool inside = child.ContainerId is not null && child.ContainerId == hub.ContainerId;
                if (inside && child.Kind == "Hub")
                {
                    FoldInto(dock, child, foldedInto);
                }
                else if (inside && child.Children.Count == 0 && child.Meters.Count == 0 && DockName().IsMatch(child.Label))
                {
                    dock.Detail = $"{dock.Label}\n{dock.Detail}";
                    dock.Label = child.Label;
                }
                else
                {
                    dock.Children.Add(child);
                }
            }
        }

        // Each controller that reaches a dock goes right beside the dock's USB4 host router, so its path is short.
        private static void OrderControllersByDock(TopologyNode host, IEnumerable<(TopologyNode Controller, TopologyNode Dock)> paths)
        {
            Dictionary<TopologyNode, TopologyNode> usb4HostOf = [];
            foreach (TopologyNode usb4 in host.Children.Where(c => c.Gen == (int)UsbGeneration.Usb4))
            {
                foreach ((TopologyNode node, _) in Descendants(usb4))
                {
                    usb4HostOf.TryAdd(node, usb4);
                }
            }

            List<TopologyNode> order = [.. host.Children];
            foreach (IGrouping<TopologyNode, TopologyNode> feeders in paths
                .Where(p => usb4HostOf.ContainsKey(p.Dock) && host.Children.Contains(p.Controller))
                .GroupBy(p => usb4HostOf[p.Dock], p => p.Controller))
            {
                List<TopologyNode> list = feeders.Distinct().Where(f => f != feeders.Key).ToList();
                order.RemoveAll(list.Contains);
                int at = order.IndexOf(feeders.Key);
                // The tunnel's own xHCI after the host router, the others (the USB 2 wires) just before it.
                order.InsertRange(at + 1, list.Where(f => f.Usb4HostId is not null));
                order.InsertRange(at, list.Where(f => f.Usb4HostId is null));
            }

            host.Children.Clear();
            host.Children.AddRange(order);
        }

        /// <summary>What a dock's one cable carries, from its paths and what hangs off it.</summary>
        internal static IReadOnlyList<string> CarriesOf(TopologyNode dock)
        {
            List<string> carries = [];
            if (dock.Children.Any(c => c.Tunneled && c.Category != DeviceCategory.Display))
            {
                carries.Add("PCIe");
            }

            if (dock.Paths?.Any(p => p.LinkBits > 480e6 * 1.01) == true)
            {
                carries.Add("USB 3");
            }

            if (dock.Paths?.Any(p => p.LinkBits is null || p.LinkBits <= 480e6 * 1.01) == true)
            {
                carries.Add("USB 2");
            }

            if (dock.Children.Any(c => c.Category == DeviceCategory.Display && c.Tunneled))
            {
                carries.Add("DisplayPort");
            }

            return carries;
        }

        /// <summary>Puts each identified USB4 cable on the dock or device it connects (the line into that node).</summary>
        public static void AttachCables(TopologyNode root, IEnumerable<Usb4Link> links)
        {
            Dictionary<string, Usb4Link> byRouter = links
                .Where(l => l.CableIdentified)
                .GroupBy(l => l.InstanceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach ((TopologyNode node, _) in Descendants(root))
            {
                if (byRouter.TryGetValue(node.Id, out Usb4Link? link))
                {
                    node.Cable = new TopologyCable(link.Description, link.NeedsAttention);
                }
            }
        }

        /// <summary>
        /// Draws the monitors carried by DisplayPort tunnels behind the dock they are plugged into (see
        /// <see cref="Displays.MatchToDocks"/>), or behind the USB4 controller when the dock isn't known.
        /// </summary>
        public static void AttachDisplays(TopologyNode root, Dictionary<string, List<DisplayMonitor>> byDock, IReadOnlyList<Usb4Link>? links)
        {
            if (byDock.Count == 0)
            {
                return;
            }

            Dictionary<string, TopologyNode> nodes = Descendants(root)
                .GroupBy(d => d.Node.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Node, StringComparer.OrdinalIgnoreCase);
            List<TopologyNode> hosts = root.Children.Where(c => c.Gen == (int)UsbGeneration.Usb4).ToList();

            foreach ((string dock, List<DisplayMonitor> monitors) in byDock)
            {
                TopologyNode? owner = dock != Displays.UnknownDock && nodes.TryGetValue(dock, out TopologyNode? d) ? d
                    : hosts.Count == 1 ? hosts[0]
                    : null;
                if (owner is null)
                {
                    continue;
                }

                // The reserved bandwidth is the dock's total; split evenly when it carries several monitors.
                Usb4Link? link = links?.FirstOrDefault(l => string.Equals(l.InstanceId, dock, StringComparison.OrdinalIgnoreCase));
                double? reserved = link?.DisplayReservedGbps / monitors.Count;
                foreach (DisplayMonitor m in monitors.Where(m => !nodes.ContainsKey(m.InstanceId)))
                {
                    string where = owner == hosts.FirstOrDefault() && dock == Displays.UnknownDock
                        ? "\nThe dock it is plugged into isn't known" + (links is null ? " (run as administrator)." : ".")
                        : string.Empty;
                    TopologyNode node = new()
                    {
                        Id = m.InstanceId,
                        Label = m.Name,
                        Detail = $"Monitor{(m.ModeText.Length > 0 ? " · " + m.ModeText : string.Empty)}"
                            + "\nVia a DisplayPort tunnel over USB4 / Thunderbolt"
                            + (link?.DisplayText is { } text ? $"\n{text}" : string.Empty)
                            + $"\nWindows reports: {m.ConnectionText}"
                            + where
                            + $"\n{m.InstanceId}",
                        Icon = DeviceCategory.Display.IconId(),
                        Category = DeviceCategory.Display,
                        Gen = (int)UsbGeneration.Usb4,
                        Tunneled = true,
                        Link = reserved is { } gbps ? new LinkSpeed(gbps * 1e9 / 8, "DisplayPort tunnel") : null,
                    };
                    owner.Children.Add(node);
                    nodes[m.InstanceId] = node;
                }
            }
        }

        /// <summary>Every node below the host, with the chain of nodes between the host and it.</summary>
        public static IEnumerable<(TopologyNode Node, IReadOnlyList<TopologyNode> Path)> Descendants(TopologyNode root)
        {
            Stack<(TopologyNode Node, TopologyNode[] Path)> stack = new();
            stack.Push((root, []));
            while (stack.Count > 0)
            {
                (TopologyNode node, TopologyNode[] path) = stack.Pop();
                TopologyNode[] childPath = node == root ? [] : [.. path, node];
                for (int i = node.Children.Count - 1; i >= 0; i--)
                {
                    TopologyNode child = node.Children[i];
                    yield return (child, childPath);
                    stack.Push((child, childPath));
                }
            }
        }

        // Adds the topology node(s) for `device` under `owner`. Folded-away nodes hand their
        // children and their byte counters to the nearest node that is drawn.
        private static void Convert(
            UsbDevice device, int gen, bool tunneled, TopologyNode owner, Dictionary<string, TopologyNode> byId,
            LinkSpeed? tunnelCap = null)
        {
            if (device.Category == DeviceCategory.Controller)
            {
                gen = Enum.GetValues<UsbGeneration>()
                    .Where(g => UsbController.LabelFor(g) == device.Kind)
                    .Select(g => (int)g)
                    .DefaultIfEmpty(gen)
                    .First();
            }

            // A dock's own USB controller is an internal detail: show its devices on the dock itself.
            if (device.IsPassThrough || (tunneled && device.Category == DeviceCategory.Controller))
            {
                owner.Meters.AddRange(device.Meters);
                foreach (UsbDevice child in device.Children)
                {
                    Convert(child, gen, tunneled, owner, byId, tunnelCap);
                }

                return;
            }

            // A device reachable twice (through its USB4 dock and again as a tunneled PCIe device) is drawn
            // once. Twice would also make the throughput sampler read its counters twice a second.
            if (byId.ContainsKey(device.InstanceId))
            {
                return;
            }

            // A PCIe device in a dock is limited by the tunnel as much as by its own lanes.
            LinkSpeed? link = tunneled && device.Link is { } own && own.Label.StartsWith("PCIe", StringComparison.Ordinal)
                ? LinkSpeed.Min(own, tunnelCap)
                : device.Link;

            string roles = device.Roles.Count > 0 ? " · " + string.Join(", ", device.Roles) : string.Empty;
            string linkText = link is null ? string.Empty : $"\nLink: {link.Label}, up to {LinkSpeeds.Format(link)}";
            TopologyNode node = new()
            {
                Id = device.InstanceId,
                Label = string.IsNullOrWhiteSpace(device.Name) ? device.Kind : device.Name,
                Detail = $"{device.Kind}{roles}{(tunneled ? " · via PCIe tunnel" : string.Empty)}{linkText}"
                    + (device.Problem == 0 ? string.Empty : $"\nNot working: {DeviceProblems.Describe(device.Problem)}")
                    + (device.WindowsName is null ? string.Empty : $"\nWindows: {device.WindowsName}")
                    + $"\n{device.InstanceId}",
                WindowsName = device.WindowsName,
                Problem = device.Problem,
                Link = link,
                Icon = device.Category.IconId(),
                Category = device.Category,
                Gen = gen,
                Tunneled = tunneled,
                Kind = device.Kind,
                ContainerId = device.ContainerId,
            };
            node.Meters.AddRange(device.Meters);
            owner.Children.Add(node);
            byId[device.InstanceId] = node;

            foreach (UsbDevice child in device.Children)
            {
                Convert(child, gen, tunneled, node, byId, tunnelCap);
            }

            // "USB Mass Storage Device" or "Standard NVM Express Controller" says less than the disk's own model name.
            // (Windows' name decides: a database name like "RTL9210 M.2 NVME Adapter" still loses to the disk model.)
            if (GenericStorageName().IsMatch(node.WindowsName ?? node.Label)
                && node.Meters.FirstOrDefault(m => m.Kind == MeterKind.Disk) is { } disk)
            {
                node.Label = DiskNameSuffix().Replace(disk.Name, string.Empty);
            }
        }

        private static TopologyNode? FindUsb4DeviceRouter(UsbReport report, Dictionary<string, TopologyNode> byId)
        {
            IEnumerable<UsbDevice> Walk(IEnumerable<UsbDevice> devices) =>
                devices.SelectMany(d => Walk(d.Children).Prepend(d));

            return Walk(report.Controllers.Where(c => c.Generation == UsbGeneration.Usb4).SelectMany(c => c.Devices))
                .Where(d => d.Kind == "USB4 / Thunderbolt router")
                .Select(d => byId.GetValueOrDefault(d.InstanceId))
                .FirstOrDefault(n => n is not null);
        }

        [GeneratedRegex(@"mass storage|nvm express controller|\buas\b|attached scsi|^\s*pci device\s*$", RegexOptions.IgnoreCase)]
        private static partial Regex GenericStorageName();

        [GeneratedRegex(@"\bdock", RegexOptions.IgnoreCase)]
        private static partial Regex DockName();

        [GeneratedRegex(@"\s+(SCSI Disk Device|USB Device|Disk Device)$", RegexOptions.IgnoreCase)]
        private static partial Regex DiskNameSuffix();
    }
}
