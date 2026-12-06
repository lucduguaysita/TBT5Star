using System.Runtime.InteropServices;
using System.Text;

namespace TBT5Star
{
    /// <summary>
    /// Reads the Windows PnP device tree and collects the USB 1.x, 2.0, 3.x and USB4
    /// controllers together with the devices connected to them.
    /// </summary>
    public sealed partial class TBT5StarCollector
    {
        private sealed class Node
        {
            public required string Id { get; init; }
            public required string Name { get; init; }
            public required string Class { get; init; }
            public required string Service { get; init; }
            public required uint RemovalPolicy { get; init; }

            /// <summary>Windows' problem code ("Code 43" in Device Manager); 0 when the device works.</summary>
            public uint Problem { get; init; }

            /// <summary>USB devices: the parent hub's port number. PCI devices: (device &lt;&lt; 16) | function. 0 otherwise.</summary>
            public uint Address { get; init; }

            /// <summary>PCI devices: the bus number. 0 otherwise.</summary>
            public uint BusNumber { get; init; }

            /// <summary>Windows' ContainerId: the same for every part of one physical device. Null for the computer's own parts.</summary>
            public Guid? ContainerId { get; init; }

            /// <summary>PCI devices: current link speed code (1 = 2.5 GT/s … 6 = 64 GT/s) and lane count. 0 otherwise.</summary>
            public uint PciLinkSpeed { get; init; }
            public uint PciLinkWidth { get; init; }

            /// <summary>USB4 routers: the upstream link's speed and width codes (see LinkSpeeds.ForUsb4Link). 0 otherwise.</summary>
            public uint Usb4LinkSpeed { get; init; }
            public uint Usb4LinkWidth { get; init; }

            /// <summary>Driver registry key ("{class-guid}\0007"), read only for network adapters.</summary>
            public string Driver { get; init; } = string.Empty;
            public Node? Parent { get; init; }
            public List<Node> Children { get; } = [];

            // "PCI", "USB", "USB4", "USBSTOR", "SCSI", "HID", "DISPLAY", ...
            public string Enumerator
            {
                get
                {
                    int slash = Id.IndexOf('\\', StringComparison.Ordinal);
                    return slash > 0 ? Id[..slash].ToUpperInvariant() : string.Empty;
                }
            }

            public bool ServiceIs(string name) =>
                string.Equals(Service, name, StringComparison.OrdinalIgnoreCase);

            public bool ClassIs(string name) =>
                string.Equals(Class, name, StringComparison.OrdinalIgnoreCase);
        }

        // Nodes from these enumerators are the physical topology. Everything else
        // (HID collections, audio endpoints, volumes...) is folded into a short
        // "what it does" list on the physical device that owns it.
        private static readonly HashSet<string> TopologyEnumerators =
            new(StringComparer.OrdinalIgnoreCase) { "PCI", "USB", "USB4", "USBSTOR", "SCSI" };

        private static readonly Dictionary<string, string> RoleByClass =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["Keyboard"] = "keyboard",
                ["Mouse"] = "mouse",
                ["Net"] = "network adapter",
                ["Bluetooth"] = "Bluetooth radio",
                ["Camera"] = "camera",
                ["Image"] = "camera",
                ["MEDIA"] = "audio",
                ["AudioEndpoint"] = "audio",
                ["DiskDrive"] = "storage",
                ["WPD"] = "portable device",
                ["Ports"] = "serial port",
                ["Printer"] = "printer",
                ["SmartCardReader"] = "smart card reader",
                ["Biometric"] = "fingerprint reader",
                ["Monitor"] = "display",
            };

        /// <summary>
        /// Snapshots the USB 1.x / 2.0 / 3.x controllers, the USB4 / Thunderbolt host routers,
        /// the physical devices behind each of them, and the PCIe devices tunneled over USB4.
        /// </summary>
        public UsbReport Collect()
        {
            DateTimeOffset now = DateTimeOffset.Now;
            if (!OperatingSystem.IsWindows())
            {
                return new UsbReport([], [], now, "TBT5Star reads the Windows PnP tree: run it on Windows.");
            }

            Node? root = DeviceTree.Load();
            if (root is null)
            {
                return new UsbReport([], [], now, "Could not open the device tree.");
            }

            List<Node> all = [];
            Flatten(root, all);

            List<Node> usb4Hosts = all.Where(n => GenerationOf(n) == UsbGeneration.Usb4).ToList();
            List<UsbController> controllers = all
                .Select(n => (Node: n, Generation: GenerationOf(n)))
                .Where(x => x.Generation is not null)
                .Select(x => new UsbController(
                    x.Generation!.Value,
                    DisplayName(x.Node),
                    x.Node.Id,
                    IsTunneled(x.Node),
                    VisibleChildren(x.Node),
                    LookedUp(x.Node),
                    x.Generation == UsbGeneration.Usb4 ? null : CompanionHost(x.Node, usb4Hosts)?.Id))
                .OrderByDescending(c => c.Generation)
                .ThenBy(c => c.IsTunneled)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Heuristic: a PCI device that Windows expects to be yanked out is
            // external, and on a PC that means it arrives through a PCIe tunnel.
            // Keep only the topmost node of each external chain.
            List<UsbDevice> tunneled = all
                .Where(n => IsExternalPci(n) && (n.Parent is null || !IsExternalPci(n.Parent)))
                .Select(ToDevice)
                .ToList();

            return new UsbReport(controllers, tunneled, now, null);
        }

        /// <summary>Writes <paramref name="report"/> as a plain-text tree.</summary>
        public static void WriteText(UsbReport report, TextWriter output)
        {
            if (report.Error is not null)
            {
                output.WriteLine(report.Error);
                return;
            }

            foreach (UsbGeneration gen in Enum.GetValues<UsbGeneration>().Reverse())
            {
                string title = UsbController.LabelFor(gen).ToUpperInvariant() + "S";
                output.WriteLine();
                output.WriteLine(title);
                output.WriteLine(new string('=', title.Length));

                List<UsbController> group = report.Controllers.Where(c => c.Generation == gen).ToList();
                if (group.Count == 0)
                {
                    output.WriteLine("  (none found)");
                }

                foreach (UsbController c in group)
                {
                    output.WriteLine();
                    output.WriteLine($"{c.Name}{(c.IsTunneled ? "  (tunneled over USB4)" : string.Empty)}"
                        + (c.Usb4HostId is null ? string.Empty : "  (carries the USB 3 tunnels of a USB4 host router)"));
                    WriteTree(output, c.Devices, string.Empty);
                }
            }

            const string pcieTitle = "EXTERNAL PCIe DEVICES (tunneled through USB4 / Thunderbolt)";
            output.WriteLine();
            output.WriteLine(pcieTitle);
            output.WriteLine(new string('=', pcieTitle.Length));
            if (report.TunneledPcieDevices.Count == 0)
            {
                output.WriteLine("  (none found)");
            }

            WriteTree(output, report.TunneledPcieDevices, string.Empty);
        }

        private static void WriteTree(TextWriter output, IReadOnlyList<UsbDevice> devices, string indent)
        {
            for (int i = 0; i < devices.Count; i++)
            {
                UsbDevice d = devices[i];
                bool last = i == devices.Count - 1;
                string roles = d.Roles.Count > 0 ? $"  [{string.Join(", ", d.Roles)}]" : string.Empty;
                string link = d.Link is null ? string.Empty : $"  <{d.Link.Label}, up to {LinkSpeeds.Format(d.Link)}>";
                // Hubs and routers: their ContainerId, which is how the topology finds the parts of one dock.
                string container = d.ContainerId is { } c && d.Kind is "Hub" or "USB4 / Thunderbolt router" ? $"  {{container {c:D}}}" : string.Empty;
                output.WriteLine($"{indent}{(last ? "`-- " : "+-- ")}{d.Kind}: {d.Name}{roles}{link}{container}");
                WriteTree(output, d.Children, indent + (last ? "    " : "|   "));
            }
        }

        private static void Flatten(Node node, List<Node> into)
        {
            into.Add(node);
            foreach (Node child in node.Children)
            {
                Flatten(child, into);
            }
        }

        private static UsbGeneration? GenerationOf(Node n)
        {
            if (n.ServiceIs("Usb4HostRouter")) { return UsbGeneration.Usb4; }
            if (n.ServiceIs("USBXHCI")) { return UsbGeneration.Usb3; }
            if (n.ServiceIs("usbehci")) { return UsbGeneration.Usb2; }
            if (n.ServiceIs("usbuhci") || n.ServiceIs("usbohci")) { return UsbGeneration.Usb1; }
            return null;
        }

        // The USB 3 tunnels of a USB4 host router come out of an xHCI that is another function of the same PCI device
        // (Intel: 00:0D.0 is the xHCI, 00:0D.2 the host router; AMD and discrete Thunderbolt controllers do the same).
        private static Node? CompanionHost(Node xhci, List<Node> usb4Hosts) =>
            xhci.Enumerator != "PCI" || xhci.Address == 0 && xhci.BusNumber == 0
                ? null
                : usb4Hosts.FirstOrDefault(h => h.Enumerator == "PCI" && h.BusNumber == xhci.BusNumber
                    && h.Address >> 16 == xhci.Address >> 16 && h.Address != xhci.Address);

        private static bool IsExternalPci(Node n) =>
            n.Enumerator == "PCI" && n.RemovalPolicy == NativeMethods.RemovalPolicyExpectSurpriseRemoval;

        // A controller that lives inside a dock or device reached through a PCIe tunnel.
        private static bool IsTunneled(Node n)
        {
            for (Node? cur = n; cur is not null; cur = cur.Parent)
            {
                if (IsExternalPci(cur)) { return true; }
            }

            return false;
        }

        private static bool IsTopology(Node n) =>
            TopologyEnumerators.Contains(n.Enumerator) && !IsLightingEndpoint(n.Id);

        // Windows Dynamic Lighting adds one child per RGB lamp array ("USB\VID_046D&PID_C547&LAMPARRAY\…_SLOT00"
        // to "_SLOT06" on a LIGHTSPEED receiver), each reporting the keyboard's or mouse's name. They are
        // not devices: shown as such, one receiver turned into eight copies of the keyboard.
        internal static bool IsLightingEndpoint(string instanceId) =>
            instanceId.Contains("&LAMPARRAY", StringComparison.OrdinalIgnoreCase);

        // The name a device reports about itself usually beats the driver's generic one ("USB Composite
        // Device"), except when the device only says what kind of thing it is: a LIGHTSPEED receiver reports
        // "USB Receiver" while Windows has named it after what's paired with it ("G915 X LIGHTSPEED").
        internal static string PickName(string busName, string pnpName)
        {
            if (busName.Length == 0) { return pnpName; }
            bool busIsGeneric = GenericBusName().IsMatch(busName);
            bool pnpIsSpecific = pnpName.Length > 0 && !GenericPnpName().IsMatch(pnpName);
            return busIsGeneric && pnpIsSpecific ? pnpName : busName;
        }

        [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(usb\s+)?(wireless\s+)?(receiver|nano receiver|input device|composite device|device)\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
        private static partial System.Text.RegularExpressions.Regex GenericBusName();

        [System.Text.RegularExpressions.GeneratedRegex(@"^\s*(usb\b|hid\b|hid-compliant\b|generic\b|unknown\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
        private static partial System.Text.RegularExpressions.Regex GenericPnpName();

        private static List<UsbDevice> VisibleChildren(Node parent) =>
            parent.Children.Where(IsTopology).Select(ToDevice).ToList();

        private static UsbDevice ToDevice(Node n)
        {
            string kind = KindOf(n);

            // What this thing does: its own class when nothing better is known,
            // plus whatever its hidden (non-topology) descendants say.
            SortedSet<string> roles = new(StringComparer.Ordinal);
            if (kind == "Device" && RoleByClass.TryGetValue(n.Class, out string? ownRole))
            {
                roles.Add(ownRole);
            }

            CollectHiddenRoles(n, roles);

            List<UsbDevice> children = VisibleChildren(n);
            List<MeterSource> meters = MetersOf(n);

            // A multi-function device's functions sit in its interface children (…&MI_xx). They are
            // not separate devices: one keyboard typically has a typing interface and a media-key
            // interface, and a wireless receiver has a keyboard and a mouse one, which used to show
            // as two keyboards or a keyboard plus a mouse. Fold them into the device: what they do
            // becomes what the device does, and their byte counters become its counters.
            if (n.ServiceIs("usbccgp"))
            {
                List<UsbDevice> functions = children.Where(c => c.IsInterface && c.Children.Count == 0).ToList();
                foreach (UsbDevice function in functions)
                {
                    roles.UnionWith(function.Roles);
                    meters.AddRange(function.Meters);
                }

                children = children.Except(functions).ToList();
            }

            DeviceCategory category = DeviceClassifier.Guess(
                n.Name, n.Class, n.Service, GenerationOf(n) is not null, roles);

            return new UsbDevice(kind, DisplayName(n), n.Id, [.. roles], children, category, meters, LinkOf(n), LookedUp(n), (int)n.Problem, n.ContainerId);
        }

        // What to call a device on screen: Windows' name, unless it's a generic one ("Generic USB Hub") and the
        // ID databases know the chip or product. Only for display: the heuristics keep using Windows' name.
        private static string DisplayName(Node n) => HardwareIds.Describe(n.Id, n.Name);

        private static string? LookedUp(Node n) => DisplayName(n) == n.Name ? null : n.Name;

        // The link this node is connected with, when Windows says (see LinkSpeeds).
        private static LinkSpeed? LinkOf(Node n)
        {
            if (n.Enumerator == "USB" && !n.Id.Contains("&MI_", StringComparison.OrdinalIgnoreCase)
                && n.Parent is { } hub && (hub.ServiceIs("USBHUB3") || hub.ServiceIs("usbhub")))
            {
                return LinkSpeeds.ForUsbPort(hub.Id, n.Address);
            }

            if (n.ServiceIs("Usb4DeviceRouter"))
            {
                // The slowest link between this router and the host: each router's negotiated upstream link when
                // Windows gives it, otherwise the router's own maximum (from its name) as the best guess.
                LinkSpeed? link = null;
                for (Node? r = n; r is not null && r.ServiceIs("Usb4DeviceRouter"); r = r.Parent)
                {
                    LinkSpeed? max = LinkSpeeds.ForUsb4Router(r.Name);
                    link = LinkSpeed.Min(link, LinkSpeeds.ForUsb4Link(r.Usb4LinkSpeed, r.Usb4LinkWidth, max) ?? max);
                }

                return link;
            }

            // A PCIe device's own link; host controllers and bridges are plumbing, not a bottleneck to show.
            if (n.Enumerator == "PCI" && GenerationOf(n) is null && !n.ServiceIs("pci"))
            {
                return LinkSpeeds.ForPci(n.PciLinkSpeed, n.PciLinkWidth);
            }

            return null;
        }

        // Where this node's byte counters can be read, if it moves data Windows keeps count of.
        private static List<MeterSource> MetersOf(Node n)
        {
            List<MeterSource> meters = [];
            if (n.ClassIs("DiskDrive"))
            {
                meters.AddRange(ThroughputProbes.DiskInterfaces(n.Id).Select(path => new MeterSource(MeterKind.Disk, path, n.Name)));
            }
            else if (n.ClassIs("Net") && ThroughputProbes.NetCfgInstanceId(n.Driver) is { } adapterId)
            {
                meters.Add(new MeterSource(MeterKind.Network, adapterId, n.Name));
            }

            return meters;
        }

        private static string KindOf(Node n)
        {
            // Controllers show up as devices too, inside docks reached through a PCIe tunnel.
            if (GenerationOf(n) is { } generation)
            {
                return UsbController.LabelFor(generation);
            }

            if (n.ServiceIs("USBHUB3") || n.ServiceIs("usbhub"))
            {
                return n.Id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase) ? "Root hub" : "Hub";
            }

            if (n.ServiceIs("Usb4DeviceRouter"))
            {
                // The host's own router, sitting right under the host router, is the USB4 equivalent of a root hub.
                bool isRoot = n.Id.Contains("ROOT", StringComparison.OrdinalIgnoreCase)
                    || n.Name.Contains("root", StringComparison.OrdinalIgnoreCase);
                return isRoot ? "USB4 root router" : "USB4 / Thunderbolt router";
            }

            if (n.ServiceIs("stornvme")) { return "NVMe controller"; }
            if (n.ServiceIs("pci")) { return "PCIe bridge"; }
            if (n.ServiceIs("usbccgp")) { return "Multi-function device"; }
            if (n.ClassIs("DiskDrive")) { return "Drive"; }
            return "Device";
        }

        private static void CollectHiddenRoles(Node n, SortedSet<string> roles)
        {
            // Stop at the next physical device: its roles belong to it, not to us.
            foreach (Node child in n.Children.Where(c => !IsTopology(c)))
            {
                if (IsLightingEndpoint(child.Id))
                {
                    roles.Add("RGB lighting");
                }
                else if (RoleByClass.TryGetValue(child.Class, out string? role))
                {
                    roles.Add(role);
                }

                CollectHiddenRoles(child, roles);
            }
        }

        private static class DeviceTree
        {
            public static Node? Load()
            {
                uint cr = NativeMethods.CM_Locate_DevNodeW(out uint rootInst, null, 0);
                return cr == NativeMethods.CrSuccess ? Build(rootInst, null) : null;
            }

            private static Node Build(uint inst, Node? parent)
            {
                string busName = GetString(inst, NativeMethods.BusReportedDeviceDesc);
                string pnpName = GetString(inst, NativeMethods.Name);
                string cls = GetString(inst, NativeMethods.Class);
                string id = GetString(inst, NativeMethods.InstanceId);
                bool isUsb = id.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase);
                bool isPci = id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase);
                bool isUsb4 = id.StartsWith(@"USB4\", StringComparison.OrdinalIgnoreCase);

                Node node = new()
                {
                    Id = id,
                    Address = isUsb || isPci ? GetUInt32(inst, NativeMethods.Address) : 0,
                    BusNumber = isPci ? GetUInt32(inst, NativeMethods.BusNumber) : 0,
                    ContainerId = isUsb || isPci || isUsb4 ? GetContainer(inst) : null,
                    PciLinkSpeed = isPci ? GetUInt32(inst, NativeMethods.PciCurrentLinkSpeed) : 0,
                    PciLinkWidth = isPci ? GetUInt32(inst, NativeMethods.PciCurrentLinkWidth) : 0,
                    Usb4LinkSpeed = isUsb4 ? GetUInt32(inst, NativeMethods.Usb4CurrentLinkSpeed) : 0,
                    Usb4LinkWidth = isUsb4 ? GetUInt32(inst, NativeMethods.Usb4NegotiatedLinkWidth) : 0,
                    Name = PickName(busName, pnpName),
                    Class = cls,
                    Service = GetString(inst, NativeMethods.Service),
                    RemovalPolicy = GetUInt32(inst, NativeMethods.RemovalPolicy),
                    Problem = GetUInt32(inst, NativeMethods.ProblemCode),
                    Driver = string.Equals(cls, "Net", StringComparison.OrdinalIgnoreCase)
                        ? GetString(inst, NativeMethods.Driver)
                        : string.Empty,
                    Parent = parent,
                };

                if (NativeMethods.CM_Get_Child(out uint child, inst, 0) == NativeMethods.CrSuccess)
                {
                    uint current = child;
                    while (true)
                    {
                        node.Children.Add(Build(current, node));
                        if (NativeMethods.CM_Get_Sibling(out uint next, current, 0) != NativeMethods.CrSuccess)
                        {
                            break;
                        }

                        current = next;
                    }
                }

                return node;
            }

            private static byte[]? GetRaw(uint inst, in NativeMethods.DevPropKey key)
            {
                uint size = 0;
                uint cr = NativeMethods.CM_Get_DevNode_PropertyW(inst, in key, out _, null, ref size, 0);
                if (cr != NativeMethods.CrBufferSmall || size == 0)
                {
                    return null;
                }

                byte[] buffer = new byte[size];
                cr = NativeMethods.CM_Get_DevNode_PropertyW(inst, in key, out _, buffer, ref size, 0);
                return cr == NativeMethods.CrSuccess ? buffer : null;
            }

            private static string GetString(uint inst, in NativeMethods.DevPropKey key)
            {
                byte[]? raw = GetRaw(inst, in key);
                return raw is null ? string.Empty : Encoding.Unicode.GetString(raw).TrimEnd('\0');
            }

            // The computer's own devices share a "null" container ({00000000-0000-0000-ffff-ffffffffffff}): that groups nothing.
            private static readonly Guid NullContainer = new("00000000-0000-0000-ffff-ffffffffffff");

            private static Guid? GetContainer(uint inst)
            {
                byte[]? raw = GetRaw(inst, in NativeMethods.ContainerId);
                if (raw is not { Length: 16 })
                {
                    return null;
                }

                Guid id = new(raw);
                return id == NullContainer || id == Guid.Empty ? null : id;
            }

            private static uint GetUInt32(uint inst, in NativeMethods.DevPropKey key)
            {
                byte[]? raw = GetRaw(inst, in key);
                return raw is { Length: >= 4 } ? BitConverter.ToUInt32(raw, 0) : 0;
            }
        }

        private static class NativeMethods
        {
            public const uint CrSuccess = 0x00;
            public const uint CrBufferSmall = 0x1A;
            public const uint RemovalPolicyExpectSurpriseRemoval = 3;

            [StructLayout(LayoutKind.Sequential)]
            public readonly struct DevPropKey(Guid fmtid, uint pid)
            {
                public readonly Guid Fmtid = fmtid;
                public readonly uint Pid = pid;
            }

            private static readonly Guid DeviceFmtid = new("a45c254e-df1c-4efd-8020-67d146a850e0");

            public static readonly DevPropKey Name = new(new Guid("b725f130-47ef-101a-a5f1-02608c9eebac"), 10);
            public static readonly DevPropKey Service = new(DeviceFmtid, 6);
            public static readonly DevPropKey Class = new(DeviceFmtid, 9);
            public static readonly DevPropKey RemovalPolicy = new(DeviceFmtid, 33);
            public static readonly DevPropKey Driver = new(DeviceFmtid, 11);
            public static readonly DevPropKey ProblemCode = new(new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 3);
            public static readonly DevPropKey InstanceId = new(new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"), 256);
            public static readonly DevPropKey BusReportedDeviceDesc = new(new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);

            // DEVPKEY_Device_Address: for a USB device, the hub port it is plugged into.
            public static readonly DevPropKey Address = new(DeviceFmtid, 30);
            public static readonly DevPropKey BusNumber = new(DeviceFmtid, 23);

            // DEVPKEY_Device_ContainerId: one id for all the parts of one physical device.
            public static readonly DevPropKey ContainerId = new(new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), 2);

            // DEVPKEY_PciDevice_CurrentLinkSpeed / CurrentLinkWidth.
            private static readonly Guid PciFmtid = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");
            public static readonly DevPropKey PciCurrentLinkSpeed = new(PciFmtid, 9);
            public static readonly DevPropKey PciCurrentLinkWidth = new(PciFmtid, 10);

            // Set by Windows' USB4 driver on each router's device node (undocumented, readable by any user):
            // 20 = the upstream link's speed code, 21 = its width code. Matched against the driver's own trace events.
            private static readonly Guid Usb4Fmtid = new("5df7e321-1c1b-4ce2-b4fa-55f4a5bc2cb6");
            public static readonly DevPropKey Usb4CurrentLinkSpeed = new(Usb4Fmtid, 20);
            public static readonly DevPropKey Usb4NegotiatedLinkWidth = new(Usb4Fmtid, 21);

            [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            public static extern uint CM_Locate_DevNodeW(out uint devInst, string? deviceId, uint flags);

            [DllImport("CfgMgr32.dll", ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            public static extern uint CM_Get_Child(out uint childInst, uint devInst, uint flags);

            [DllImport("CfgMgr32.dll", ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            public static extern uint CM_Get_Sibling(out uint siblingInst, uint devInst, uint flags);

            [DllImport("CfgMgr32.dll", ExactSpelling = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            public static extern uint CM_Get_DevNode_PropertyW(
                uint devInst,
                in DevPropKey propertyKey,
                out uint propertyType,
                byte[]? buffer,
                ref uint bufferSize,
                uint flags);
        }
    }
}
