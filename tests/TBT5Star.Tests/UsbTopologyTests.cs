using static TBT5Star.Tests.TestData;

namespace TBT5Star.Tests
{
    public class UsbTopologyTests
    {
        private const string Usb3Host = @"PCI\VEN_8086&DEV_A0ED&SUBSYS_00000000&REV_20\3&11583659&0&A0";
        private const string Usb4Host = @"PCI\VEN_8086&DEV_7EC2&SUBSYS_00000000&REV_10\3&11583659&0&68";
        private const string DockId = @"USB4\VID_8087&PID_5786\6&2B3C4D5E&0&1";
        private const string NvmeId = @"PCI\VEN_144D&DEV_A80C&SUBSYS_A801144D&REV_00\8&1&0&0";
        private const string DockXhciId = @"PCI\VEN_8086&DEV_5787&SUBSYS_00000000&REV_02\8&2&0&0";
        private const string EthernetId = @"USB\VID_0BDA&PID_8153\000001";

        private static readonly LinkSpeed Usb4Link40 = LinkSpeeds.ForUsb4Link(0x4, 0x2, null)!;
        private static readonly LinkSpeed Pcie4x4 = LinkSpeeds.ForPci(4, 4)!;
        private static readonly LinkSpeed Usb5 = Gbps(5, "USB 3.2 Gen 1 (5 Gbit/s)");

        private static Dictionary<string, TopologyNode> ById(TopologyNode root) =>
            UsbTopology.Descendants(root).ToDictionary(d => d.Node.Id, d => d.Node, StringComparer.OrdinalIgnoreCase);

        [Fact]
        public void The_host_is_the_centre()
        {
            TopologyNode host = UsbTopology.Build(Report([]), "MY-PC");
            Assert.Equal(UsbTopology.HostId, host.Id);
            Assert.Equal("MY-PC", host.Label);
            Assert.Equal("icon-computer", host.Icon);
            Assert.Equal(0, host.Gen);
            Assert.Empty(host.Children);
        }

        [Fact]
        public void Root_hubs_and_interfaces_are_folded_away()
        {
            UsbDevice keyboard = Device(@"USB\VID_046D&PID_C33F\6&1", name: "Logitech G815", category: DeviceCategory.Keyboard,
                children: [Device(@"USB\VID_046D&PID_C33F&MI_00\7&1", name: "HID Keyboard Device"),
                           Device(@"USB\VID_046D&PID_C33F&MI_01\7&2", name: "USB Input Device")]);
            UsbDevice hub = Device(@"USB\VID_2109&PID_0817\5&1", "Hub", "VIA Labs hub", DeviceCategory.Hub, children: [keyboard]);
            UsbDevice rootHub = Device(@"USB\ROOT_HUB30\4&1&0&0", "Root hub", "USB Root Hub (USB 3.0)", children: [hub]);
            UsbReport report = Report([Controller(UsbGeneration.Usb3, Usb3Host, rootHub)]);

            TopologyNode host = UsbTopology.Build(report, "PC");

            TopologyNode controller = Assert.Single(host.Children);
            Assert.Equal(Usb3Host, controller.Id);
            Assert.Equal("USB 3.x controller", controller.Label);
            Assert.Equal($"Usb3 controller\n{Usb3Host}", controller.Detail);
            Assert.Equal("icon-controller", controller.Icon);
            Assert.Equal(3, controller.Gen);

            TopologyNode hubNode = Assert.Single(controller.Children);
            Assert.Equal("VIA Labs hub", hubNode.Label);
            TopologyNode keyboardNode = Assert.Single(hubNode.Children);
            Assert.Equal("Logitech G815", keyboardNode.Label);
            Assert.Equal("icon-keyboard", keyboardNode.Icon);
            Assert.Equal(3, keyboardNode.Gen);
            Assert.False(keyboardNode.Tunneled);
            Assert.Empty(keyboardNode.Children);
        }

        [Fact]
        public void Controller_detail_names_windows_name_when_the_label_was_looked_up()
        {
            UsbController controller = new(UsbGeneration.Usb3, "Intel 600 Series USB 3.2", Usb3Host, false, [],
                WindowsName: "USB 3.20 eXtensible Host Controller - 1.20 (Microsoft)");
            TopologyNode node = Assert.Single(UsbTopology.Build(Report([controller]), "PC").Children);
            Assert.Equal($"Windows: USB 3.20 eXtensible Host Controller - 1.20 (Microsoft)\n{Usb3Host}", node.Detail);
        }

        [Fact]
        public void Device_detail_lists_kind_roles_link_problem_windows_name_and_id()
        {
            UsbDevice device = Device(@"USB\VID_046D&PID_085E\1", name: "Logitech BRIO", roles: ["camera", "audio"],
                link: new LinkSpeed(480e6 / 8, "USB 2.0 (480 Mbit/s)"), windowsName: "USB Composite Device", problem: 43);
            TopologyNode host = UsbTopology.Build(Report([Controller(UsbGeneration.Usb3, Usb3Host, device)]), "PC");

            TopologyNode node = ById(host)[device.InstanceId];
            Assert.Equal(
                "Device · camera, audio\nLink: USB 2.0 (480 Mbit/s), up to 60.0 MB/s"
                + "\nNot working: Stopped after reporting problems: not recognized (code 43)"
                + "\nWindows: USB Composite Device\n" + device.InstanceId,
                node.Detail);
            Assert.Equal(43, node.Problem);
            Assert.Equal(480e6, node.LinkBits);
            Assert.Equal("USB Composite Device", node.WindowsName);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void A_nameless_device_is_labelled_by_its_kind(string name)
        {
            UsbDevice device = Device(@"USB\VID_1\1", "Multi-function device", name);
            TopologyNode host = UsbTopology.Build(Report([Controller(UsbGeneration.Usb2, Usb3Host, device)]), "PC");
            Assert.Equal("Multi-function device", ById(host)[device.InstanceId].Label);
        }

        [Fact]
        public void Meters_of_folded_parts_go_to_the_device_drawn()
        {
            MeterSource disk = new(MeterKind.Disk, @"\\?\disk1", "Samsung PSSD T7 SCSI Disk Device");
            UsbDevice drive = Device(@"USB\VID_04E8&PID_4001\SN1", name: "Samsung T7", category: DeviceCategory.Storage,
                children: [Device(@"SCSI\Disk&Ven_Samsung&Prod_PSSD_T7\7&1", name: "Samsung PSSD T7 SCSI Disk Device", meters: [disk])]);
            TopologyNode host = UsbTopology.Build(Report([Controller(UsbGeneration.Usb3, Usb3Host, drive)]), "PC");

            TopologyNode node = ById(host)[drive.InstanceId];
            Assert.Equal([disk], node.Meters);
            Assert.Empty(node.Children);
            Assert.Equal("Samsung T7", node.Label); // a specific name is kept
        }

        [Theory]
        [InlineData("USB Mass Storage Device", null)]
        [InlineData("USB Attached SCSI (UAS) Mass Storage Device", null)]
        [InlineData("Standard NVM Express Controller", null)]
        [InlineData("PCI Device", null)]
        // Windows' name decides: a database name still loses to the disk's own model name.
        [InlineData("RTL9210 M.2 NVME Adapter", "UAS Mass Storage Device")]
        public void A_generic_storage_name_is_replaced_by_the_disk_model(string name, string? windowsName)
        {
            MeterSource disk = new(MeterKind.Disk, @"\\?\disk1", "Samsung SSD 990 PRO 2TB SCSI Disk Device");
            UsbDevice drive = Device(@"USB\VID_0BDA&PID_9210\SN1", name: name, category: DeviceCategory.Storage, windowsName: windowsName,
                children: [Device(@"USBSTOR\Disk&Ven_Samsung\7&1", meters: [disk])]);
            TopologyNode host = UsbTopology.Build(Report([Controller(UsbGeneration.Usb3, Usb3Host, drive)]), "PC");

            Assert.Equal("Samsung SSD 990 PRO 2TB", ById(host)[drive.InstanceId].Label);
        }

        [Fact]
        public void A_generic_name_without_a_disk_is_kept()
        {
            UsbDevice drive = Device(@"USB\VID_0BDA&PID_9210\SN1", name: "USB Mass Storage Device",
                meters: [new MeterSource(MeterKind.Network, "{guid}", "Ethernet 3")]);
            TopologyNode host = UsbTopology.Build(Report([Controller(UsbGeneration.Usb3, Usb3Host, drive)]), "PC");
            Assert.Equal("USB Mass Storage Device", ById(host)[drive.InstanceId].Label);
        }

        // A dock on the USB4 controller, with an NVMe drive and a USB controller (with an Ethernet adapter) reached
        // through its PCIe tunnel. Windows lists the dock's USB controller both as a controller and in the PCIe tree.
        private static UsbReport DockReport(LinkSpeed? dockLink = null, LinkSpeed? nvmeLink = null, LinkSpeed? ethernetLink = null)
        {
            UsbDevice dock = Device(DockId, "USB4 / Thunderbolt router", "CalDigit TS5", DeviceCategory.Dock, dockLink ?? Usb4Link40);
            UsbDevice rootRouter = Device(@"USB4\ROOT_DEVICE_ROUTER\5&1", "USB4 root router", children: [dock]);
            UsbDevice ethernet = Device(EthernetId, name: "Realtek USB GbE", category: DeviceCategory.Network, link: ethernetLink ?? Usb5);
            UsbDevice dockRootHub = Device(@"USB\ROOT_HUB30\9&1", "Root hub", children: [ethernet]);

            UsbController usb4 = Controller(UsbGeneration.Usb4, Usb4Host, rootRouter);
            UsbController dockXhci = new(UsbGeneration.Usb3, "Dock xHCI", DockXhciId, IsTunneled: true, [dockRootHub]);

            UsbDevice nvme = Device(NvmeId, name: "Samsung SSD 990 PRO", category: DeviceCategory.Storage, link: nvmeLink ?? Pcie4x4);
            UsbDevice xhciAsDevice = Device(DockXhciId, "USB 3.x controller", "Dock xHCI", DeviceCategory.Controller, children: [dockRootHub]);
            UsbDevice bridge = Device(@"PCI\VEN_8086&DEV_5786\7&1", "PCIe bridge", children: [nvme, xhciAsDevice]);

            return Report([usb4, dockXhci], [bridge]);
        }

        [Fact]
        public void Tunneled_controllers_are_not_drawn_at_the_top()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            TopologyNode usb4 = Assert.Single(host.Children);
            Assert.Equal(Usb4Host, usb4.Id);
            Assert.Equal(4, usb4.Gen);
            Assert.DoesNotContain(UsbTopology.Descendants(host), d => d.Node.Id == DockXhciId);
        }

        [Fact]
        public void Tunneled_pcie_devices_hang_off_the_dock()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");

            TopologyNode dock = Assert.Single(Assert.Single(host.Children).Children);
            Assert.Equal(DockId, dock.Id);
            Assert.False(dock.Tunneled);
            Assert.Same(Usb4Link40, dock.Link);
            Assert.Equal([NvmeId, EthernetId], dock.Children.Select(c => c.Id));

            TopologyNode nvme = dock.Children[0];
            Assert.True(nvme.Tunneled);
            Assert.Equal(4, nvme.Gen);
            Assert.Contains(" · via PCIe tunnel", nvme.Detail);

            // The dock's own controller is folded away; what hangs off it keeps its USB generation.
            TopologyNode ethernet = dock.Children[1];
            Assert.True(ethernet.Tunneled);
            Assert.Equal(3, ethernet.Gen);
        }

        [Fact]
        public void A_tunneled_pcie_link_is_capped_by_the_tunnel()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            TopologyNode nvme = ById(host)[NvmeId];
            Assert.Equal(32e9, nvme.LinkBits!.Value, 1e-3);
            Assert.Equal("PCIe tunnel over USB4 40 Gbit/s (2 × 20)", nvme.Link!.Label);
            Assert.Contains("\nLink: PCIe tunnel over USB4 40 Gbit/s (2 × 20), up to 4.00 GB/s", nvme.Detail);
        }

        [Fact]
        public void A_tunneled_pcie_link_slower_than_the_tunnel_is_kept()
        {
            LinkSpeed pcie3x1 = LinkSpeeds.ForPci(3, 1)!;
            TopologyNode host = UsbTopology.Build(DockReport(nvmeLink: pcie3x1), "PC");
            Assert.Same(pcie3x1, ById(host)[NvmeId].Link);
        }

        [Fact]
        public void A_tunneled_usb_link_is_not_capped()
        {
            // A 10 Gbit/s USB4 link carries an 8 Gbit/s tunnel; a 10 Gbit/s USB link behind it is shown as it is.
            LinkSpeed usb10 = Gbps(10, "USB 3.2 Gen 2 (10 Gbit/s)");
            TopologyNode host = UsbTopology.Build(DockReport(dockLink: LinkSpeeds.ForUsb4Link(0x8, 0x1, null), ethernetLink: usb10), "PC");
            Assert.Same(usb10, ById(host)[EthernetId].Link);
        }

        [Fact]
        public void Without_a_dock_tunneled_devices_hang_off_the_usb4_controller_uncapped()
        {
            UsbDevice nvme = Device(NvmeId, name: "Samsung SSD 990 PRO", link: Pcie4x4);
            UsbReport report = Report([Controller(UsbGeneration.Usb4, Usb4Host)], [nvme]);

            TopologyNode usb4 = Assert.Single(UsbTopology.Build(report, "PC").Children);
            TopologyNode node = Assert.Single(usb4.Children);
            Assert.Equal(NvmeId, node.Id);
            Assert.True(node.Tunneled);
            Assert.Same(Pcie4x4, node.Link);
        }

        [Fact]
        public void Without_any_usb4_controller_tunneled_devices_hang_off_the_host()
        {
            UsbDevice nvme = Device(NvmeId, name: "Samsung SSD 990 PRO");
            TopologyNode host = UsbTopology.Build(Report([], [nvme]), "PC");
            Assert.Equal(NvmeId, Assert.Single(host.Children).Id);
        }

        [Fact]
        public void A_device_reachable_twice_is_drawn_once()
        {
            // The NVMe drive shows up under the dock and again (with different case) as a tunneled PCIe device.
            UsbDevice nvme = Device(NvmeId, name: "Samsung SSD 990 PRO", link: Pcie4x4);
            UsbDevice dock = Device(DockId, "USB4 / Thunderbolt router", "Dock", DeviceCategory.Dock, Usb4Link40, children: [nvme]);
            UsbDevice again = nvme with { InstanceId = NvmeId.ToLowerInvariant() };
            UsbReport report = Report([Controller(UsbGeneration.Usb4, Usb4Host, dock)], [again]);

            TopologyNode host = UsbTopology.Build(report, "PC");

            var drawn = UsbTopology.Descendants(host).Where(d => d.Node.Id.Equals(NvmeId, StringComparison.OrdinalIgnoreCase)).ToList();
            TopologyNode node = Assert.Single(drawn).Node;
            Assert.Equal(NvmeId, node.Id);   // the first one found, under the dock
            Assert.False(node.Tunneled);
        }

        [Fact]
        public void Descendants_lists_every_node_below_the_root_with_its_path()
        {
            TopologyNode root = Node("host");
            TopologyNode a = Node("A"), a1 = Node("A1"), a2 = Node("A2"), b = Node("B"), a2x = Node("A2x");
            root.Children.AddRange([a, b]);
            a.Children.AddRange([a1, a2]);
            a2.Children.Add(a2x);

            Dictionary<string, string> paths = UsbTopology.Descendants(root)
                .ToDictionary(d => d.Node.Id, d => string.Join("/", d.Path.Select(p => p.Id)));

            Assert.Equal(
                new Dictionary<string, string> { ["A"] = "", ["B"] = "", ["A1"] = "A", ["A2"] = "A", ["A2x"] = "A/A2" },
                paths);
        }

        [Fact]
        public void Descendants_of_a_lone_root_is_empty() => Assert.Empty(UsbTopology.Descendants(Node("host")));

        [Fact]
        public void AttachCables_puts_identified_cables_on_their_dock()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            Usb4Link slow = Link(DockId.ToLowerInvariant(), laneGbps: 10, upstreamMax: 20, deviceMax: 20, cableAsymmetric: false);

            UsbTopology.AttachCables(host, [slow]);

            TopologyCable cable = ById(host)[DockId].Cable!;
            Assert.Equal(slow.Description, cable.Description);
            Assert.True(cable.NeedsAttention);
            Assert.All(UsbTopology.Descendants(host).Where(d => d.Node.Id != DockId), d => Assert.Null(d.Node.Cable));
        }

        [Fact]
        public void AttachCables_ignores_links_whose_cable_is_not_identified()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            UsbTopology.AttachCables(host, [Link(DockId), Link(DockId, laneGbps: 0, cableInfo: 0x1)]);
            Assert.Null(ById(host)[DockId].Cable);
        }

        [Fact]
        public void AttachCables_takes_the_first_of_duplicate_links()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            Usb4Link first = Link(DockId, cableAsymmetric: true), second = Link(DockId, cableAsymmetric: false, laneGbps: 10);
            UsbTopology.AttachCables(host, [first, second]);
            Assert.Equal(first.Description, ById(host)[DockId].Cable!.Description);
        }

        [Fact]
        public void AttachDisplays_puts_monitors_behind_their_dock_and_splits_the_bandwidth()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            DisplayMonitor m1 = Monitor("GSM9E9D", DisplayMonitor.DisplayPortExternal);
            DisplayMonitor m2 = Monitor("DEL4321", DisplayMonitor.DisplayPortUsbTunnel);
            Usb4Link link = Link(DockId, displayTunnels: 2, displayReserved: 20);

            UsbTopology.AttachDisplays(host, new() { [DockId] = [m1, m2] }, [link]);

            TopologyNode dock = ById(host)[DockId];
            List<TopologyNode> monitors = dock.Children.Where(c => c.Category == DeviceCategory.Display).ToList();
            Assert.Equal([m1.InstanceId, m2.InstanceId], monitors.Select(m => m.Id));
            Assert.All(monitors, m =>
            {
                Assert.True(m.Tunneled);
                Assert.Equal(4, m.Gen);
                Assert.Equal("icon-display", m.Icon);
                Assert.Equal(10e9, m.LinkBits!.Value, 1e-3);
                Assert.StartsWith("Monitor · 2560 × 1440 at 144 Hz\nVia a DisplayPort tunnel", m.Detail);
                Assert.DoesNotContain("isn't known", m.Detail);
            });
            Assert.Equal("GSM9E9D", monitors[0].Label);
        }

        [Fact]
        public void AttachDisplays_twice_does_not_draw_a_monitor_twice()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            Dictionary<string, List<DisplayMonitor>> byDock = new() { [DockId] = [Monitor("GSM9E9D", DisplayMonitor.DisplayPortUsbTunnel)] };
            UsbTopology.AttachDisplays(host, byDock, null);
            UsbTopology.AttachDisplays(host, byDock, null);
            Assert.Single(ById(host)[DockId].Children, c => c.Category == DeviceCategory.Display);
        }

        [Fact]
        public void AttachDisplays_with_an_unknown_dock_uses_the_only_usb4_controller()
        {
            TopologyNode host = UsbTopology.Build(DockReport(), "PC");
            DisplayMonitor m = Monitor("GSM9E9D", DisplayMonitor.DisplayPortUsbTunnel);

            UsbTopology.AttachDisplays(host, new() { [Displays.UnknownDock] = [m] }, null);

            TopologyNode node = Assert.Single(host.Children[0].Children, c => c.Id == m.InstanceId);
            Assert.Null(node.Link);
            Assert.Contains("\nThe dock it is plugged into isn't known (run as administrator).", node.Detail);
        }

        [Fact]
        public void AttachDisplays_with_an_unknown_dock_and_two_usb4_controllers_draws_nothing()
        {
            UsbReport report = Report([Controller(UsbGeneration.Usb4, Usb4Host), Controller(UsbGeneration.Usb4, Usb4Host + "1")]);
            TopologyNode host = UsbTopology.Build(report, "PC");
            UsbTopology.AttachDisplays(host, new() { [Displays.UnknownDock] = [Monitor("GSM9E9D", DisplayMonitor.DisplayPortUsbTunnel)] }, null);
            Assert.Equal(2, UsbTopology.Descendants(host).Count());
        }

        // ---------- a dock is one box, however many controllers Windows lists its parts under ----------

        private const string PchXhci = @"PCI\VEN_8086&DEV_7E7D&SUBSYS_00000000&REV_20\3&11583659&0&A0";
        private const string TbtXhci = @"PCI\VEN_8086&DEV_7EC0&SUBSYS_00000000&REV_10\3&11583659&0&68";
        private const string DockHub3 = @"USB\VID_8087&PID_5787\1";
        private const string DockHub2 = @"USB\VID_8087&PID_5786\2";
        private const string DockInnerHub = @"USB\VID_2109&PID_2822\3";
        private const string BillboardId = @"USB\VID_2B89&PID_5D10\4";
        private const string WebcamId = @"USB\VID_046D&PID_085E\5";
        private const string KeyboardId = @"USB\VID_046D&PID_C33F\6";
        private static readonly Guid DockContainer = new("11111111-2222-3333-4444-555555555555");
        private static readonly LinkSpeed Usb10 = Gbps(10, "USB 3.2 Gen 2 (10 Gbit/s)");
        private static readonly LinkSpeed Usb480 = new(480e6 / 8, "USB 2.0 (480 Mbit/s)");

        // A Thunderbolt 5 dock as Windows sees it: a router under the USB4 host, an NVMe drive in the PCIe tunnel, its
        // USB 3 hub under the xHCI paired with the USB4 host, and the USB 2 half of that hub under the chipset's xHCI.
        private static UsbReport SplitDockReport(Guid? routerContainer = null, bool secondTunnelHub = false)
        {
            UsbDevice dock = Device(DockId, "USB4 / Thunderbolt router", "USB4 Router (2.0), Ugreen", DeviceCategory.Dock, Usb4Link40, container: routerContainer);
            UsbController usb4 = Controller(UsbGeneration.Usb4, Usb4Host, Device(@"USB4\ROOT_DEVICE_ROUTER\5&1", "USB4 root router", children: [dock]));

            UsbDevice ethernet = Device(EthernetId, name: "Realtek USB GbE", category: DeviceCategory.Network, link: Usb5);
            UsbDevice hub3 = Device(DockHub3, "Hub", "USB3 HUB (Intel)", DeviceCategory.Hub, Usb10, children: [ethernet], container: DockContainer);
            List<UsbDevice> tunnelHubs = [hub3];
            if (secondTunnelHub)
            {
                tunnelHubs.Add(Device(@"USB\VID_05E3&PID_0626\9", "Hub", "Genesys hub", DeviceCategory.Hub, Usb5, container: Guid.NewGuid()));
            }

            UsbController tbt = Controller(UsbGeneration.Usb3, TbtXhci, Device(@"USB\ROOT_HUB30\4&2", "Root hub", children: tunnelHubs)) with { Usb4HostId = Usb4Host };

            UsbDevice billboard = Device(BillboardId, name: "TBT5 Docking Station 17-in-1", link: Usb480, container: DockContainer);
            UsbDevice webcam = Device(WebcamId, name: "Logitech BRIO", category: DeviceCategory.Camera, link: Usb480, container: Guid.NewGuid());
            UsbDevice inner = Device(DockInnerHub, "Hub", "USB2.0 Hub (VIA Labs)", DeviceCategory.Hub, Usb480, children: [billboard, webcam], container: DockContainer);
            UsbDevice hub2 = Device(DockHub2, "Hub", "USB2.0 Hub (Intel)", DeviceCategory.Hub, Usb480, children: [inner], container: DockContainer);
            UsbDevice keyboard = Device(KeyboardId, name: "Logitech G815", category: DeviceCategory.Keyboard, link: Gbps(0.012, "USB 1.1 (12 Mbit/s)"));
            UsbController pch = Controller(UsbGeneration.Usb3, PchXhci, Device(@"USB\ROOT_HUB30\4&1", "Root hub", children: [keyboard, hub2]));

            UsbDevice nvme = Device(NvmeId, name: "Samsung SSD 990 PRO", category: DeviceCategory.Storage, link: Pcie4x4);
            return Report([usb4, pch, tbt], [nvme]);
        }

        [Fact]
        public void A_dock_split_across_controllers_is_one_box()
        {
            TopologyNode host = UsbTopology.Build(SplitDockReport(), "PC");
            TopologyNode dock = ById(host)[DockId];

            Assert.True(dock.Box);
            // Its hubs are folded away; the identity device names the box; what is plugged in hangs off it.
            Assert.Equal("TBT5 Docking Station 17-in-1", dock.Label);
            Assert.StartsWith("USB4 Router (2.0), Ugreen\n", dock.Detail);
            Assert.Equal([NvmeId, EthernetId, WebcamId], dock.Children.Select(c => c.Id));
            Assert.DoesNotContain(UsbTopology.Descendants(host), d => d.Node.Kind == "Hub" || d.Node.Id == BillboardId);

            Assert.Equal(["PCIe", "USB 3", "USB 2"], dock.Carries);
            Assert.Contains("\nAlso reached through: USB 3.2 Gen 2 (10 Gbit/s), tunneled over USB4; USB 2.0 (480 Mbit/s)", dock.Detail);
        }

        [Fact]
        public void Each_controller_reaching_a_dock_has_a_path_into_it()
        {
            TopologyNode host = UsbTopology.Build(SplitDockReport(), "PC");
            List<DockPath> paths = ById(host)[DockId].Paths!;

            Assert.Equal(2, paths.Count);
            Assert.Equal(TbtXhci, paths[0].From);
            Assert.Equal(10e9, paths[0].LinkBits!.Value, 1e-3);
            Assert.Equal("USB 3.2 Gen 2 (10 Gbit/s), tunneled over USB4\nfrom USB 3.x controller (USB4 tunnels) to USB3 HUB (Intel), inside TBT5 Docking Station 17-in-1", paths[0].Description);
            Assert.Equal(PchXhci, paths[1].From);
            Assert.Equal(480e6, paths[1].LinkBits!.Value, 1e-3);

            // The controllers keep only what isn't in the dock, and sit either side of the USB4 host router.
            Assert.Equal([PchXhci, Usb4Host, TbtXhci], host.Children.Select(c => c.Id));
            Assert.Equal([KeyboardId], host.Children[0].Children.Select(c => c.Id));
            Assert.Empty(host.Children[2].Children);

            // The xHCI paired with the USB4 host router says what it is; the chipset's doesn't change.
            Assert.Equal("USB 3.x controller (USB4 tunnels)", host.Children[2].Label);
            Assert.StartsWith(UsbTopology.Usb4TunnelsNote, host.Children[2].Detail);
            Assert.Equal("USB 3.x controller", host.Children[0].Label);
        }

        [Fact]
        public void Two_hubs_on_the_tunnel_controller_are_matched_by_container_only()
        {
            // Unknown router container and two hubs: the dock's can't be told apart from a hub in the other USB-C port.
            TopologyNode guessed = UsbTopology.Build(SplitDockReport(secondTunnelHub: true), "PC");
            Assert.Null(ById(guessed)[DockId].Paths);
            Assert.Contains(DockHub3, ById(guessed).Keys);

            // The router in the dock's container settles it, and the other hub stays where it is.
            TopologyNode matched = UsbTopology.Build(SplitDockReport(routerContainer: DockContainer, secondTunnelHub: true), "PC");
            Assert.Equal([TbtXhci, PchXhci], ById(matched)[DockId].Paths!.Select(p => p.From));
            Assert.Single(matched.Children.Single(c => c.Id == TbtXhci).Children, c => c.Label == "Genesys hub");
        }

        [Fact]
        public void A_daisy_chained_docks_hub_goes_to_its_own_dock()
        {
            Guid second = Guid.NewGuid();
            const string Dock2 = @"USB4\VID_8087&PID_5786\7&1";
            const string Dock2Hub = @"USB\VID_8087&PID_0B26\8";
            UsbDevice drive = Device(@"USB\VID_0BC2&PID_2344\9", name: "Seagate", category: DeviceCategory.Storage, link: Usb5);
            UsbDevice hub2 = Device(Dock2Hub, "Hub", "Dock 2 hub", DeviceCategory.Hub, Usb10, children: [drive], container: second);
            UsbDevice hub1 = Device(DockHub3, "Hub", "Dock 1 hub", DeviceCategory.Hub, Usb10, children: [hub2], container: DockContainer);
            UsbDevice router2 = Device(Dock2, "USB4 / Thunderbolt router", "Dock 2", DeviceCategory.Dock, Usb4Link40, container: second);
            UsbDevice router1 = Device(DockId, "USB4 / Thunderbolt router", "Dock 1", DeviceCategory.Dock, Usb4Link40, children: [router2], container: DockContainer);
            UsbReport report = Report([
                Controller(UsbGeneration.Usb4, Usb4Host, router1),
                Controller(UsbGeneration.Usb3, TbtXhci, hub1) with { Usb4HostId = Usb4Host }]);

            Dictionary<string, TopologyNode> nodes = ById(UsbTopology.Build(report, "PC"));

            Assert.Equal([Dock2], nodes[DockId].Children.Select(c => c.Id));
            Assert.Equal([drive.InstanceId], nodes[Dock2].Children.Select(c => c.Id));
            // Dock 2's USB 3 runs through dock 1, which its path starts from.
            Assert.Equal(DockId, Assert.Single(nodes[Dock2].Paths!).From);
        }

        [Fact]
        public void Without_a_usb4_router_nothing_is_grouped()
        {
            UsbDevice hub = Device(DockHub3, "Hub", "Hub", DeviceCategory.Hub, Usb10, container: DockContainer);
            TopologyNode host = UsbTopology.Build(Report([Controller(UsbGeneration.Usb3, Usb3Host, hub)]), "PC");
            Assert.Equal(DockHub3, Assert.Single(Assert.Single(host.Children).Children).Id);
            Assert.DoesNotContain(UsbTopology.Descendants(host), d => d.Node.Box);
        }

        [Fact]
        public void The_dock_box_is_in_the_json_and_the_grouping_keys_are_not()
        {
            TopologyNode host = UsbTopology.Build(SplitDockReport(), "PC");
            string json = System.Text.Json.JsonSerializer.Serialize(host, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

            Assert.Contains("\"box\":true", json);
            Assert.Contains("\"carries\":[\"PCIe\",\"USB 3\",\"USB 2\"]", json);
            Assert.Contains($"\"paths\":[{{\"from\":{System.Text.Json.JsonSerializer.Serialize(TbtXhci)}", json);
            Assert.DoesNotContain("containerId", json);
            Assert.DoesNotContain("usb4HostId", json);
        }

        private static TopologyNode Node(string id) => new() { Id = id, Label = id, Detail = id, Icon = "icon-usb" };
    }
}
