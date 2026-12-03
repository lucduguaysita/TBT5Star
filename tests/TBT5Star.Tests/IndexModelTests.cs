using TBT5Star.Pages;
using static TBT5Star.Tests.TestData;

namespace TBT5Star.Tests
{
    /// <summary>Pages/Index.cshtml.cs: the <see cref="DeviceTree"/> the device list draws, and the device count.</summary>
    public class IndexModelTests
    {
        private static readonly LinkSpeed Pcie4x4 = LinkSpeeds.ForPci(4, 4)!;          // ~63 Gbit/s
        private static readonly LinkSpeed Pcie3x1 = LinkSpeeds.ForPci(3, 1)!;          // ~7.9 Gbit/s
        private static readonly LinkSpeed Tunnel40 = LinkSpeeds.TunnelOver(Gbps(40, "USB4 40 Gbit/s (2 × 20)"));
        private static readonly LinkSpeed Usb10 = Gbps(10, "USB 3.2 Gen 2 (10 Gbit/s)");

        [Fact]
        public void LinkOf_caps_a_tunneled_pcie_link_by_the_tunnel()
        {
            DeviceTree tree = new([], null, Tunneled: true, TunnelCap: Tunnel40);
            Assert.Same(Tunnel40, tree.LinkOf(Device(@"PCI\VEN_144D&DEV_A80C\1", link: Pcie4x4)));
        }

        [Fact]
        public void LinkOf_keeps_a_tunneled_pcie_link_slower_than_the_tunnel()
        {
            DeviceTree tree = new([], null, Tunneled: true, TunnelCap: Tunnel40);
            Assert.Same(Pcie3x1, tree.LinkOf(Device(@"PCI\VEN_144D&DEV_A80C\1", link: Pcie3x1)));
        }

        [Fact]
        public void LinkOf_does_not_cap_without_a_tunnel()
        {
            DeviceTree tree = new([], null, Tunneled: false, TunnelCap: Tunnel40);
            Assert.Same(Pcie4x4, tree.LinkOf(Device(@"PCI\VEN_144D&DEV_A80C\1", link: Pcie4x4)));
        }

        [Fact]
        public void LinkOf_does_not_cap_a_usb_link_behind_a_tunnel()
        {
            // A USB device on a dock's own controller: its USB link is what it is, the tunnel is upstream of it.
            LinkSpeed fastUsb = Gbps(40, "USB 4 something fast");
            DeviceTree tree = new([], null, Tunneled: true, TunnelCap: Gbps(1, "PCIe tunnel"));
            Assert.Same(fastUsb, tree.LinkOf(Device(@"USB\VID_0BDA&PID_8153\1", link: fastUsb)));
        }

        [Fact]
        public void LinkOf_with_an_unknown_tunnel_keeps_the_own_link()
        {
            DeviceTree tree = new([], null, Tunneled: true, TunnelCap: null);
            Assert.Same(Pcie4x4, tree.LinkOf(Device(@"PCI\VEN_144D&DEV_A80C\1", link: Pcie4x4)));
            Assert.Null(tree.LinkOf(Device(@"PCI\VEN_144D&DEV_A80C\2")));
        }

        [Fact]
        public void BitsOf_is_the_link_in_bits()
        {
            DeviceTree tree = new([], 5e9);
            Assert.Equal(10e9, tree.BitsOf(Device(@"USB\VID_1\1", link: Usb10)));
        }

        [Theory]
        [InlineData("Root hub", @"USB\ROOT_HUB30\4&1&0&0")]
        [InlineData("USB4 root router", @"USB4\ROOT_DEVICE_ROUTER\5&1")]
        [InlineData("PCIe bridge", @"PCI\VEN_8086&DEV_15EF\7&1")]
        [InlineData("Device", @"USB\VID_046D&PID_C547&MI_00\7&1")]
        public void BitsOf_passes_the_parent_link_through_plumbing(string kind, string instanceId)
        {
            DeviceTree tree = new([], 5e9);
            Assert.Equal(5e9, tree.BitsOf(Device(instanceId, kind)));
        }

        [Fact]
        public void BitsOf_a_real_device_without_a_link_is_unknown()
        {
            // A device's own link isn't its parent's: don't paint it with the parent's colour.
            DeviceTree tree = new([], 5e9);
            Assert.Null(tree.BitsOf(Device(@"USB\VID_046D&PID_C547\1")));
        }

        [Fact]
        public void BitsOf_uses_the_capped_link()
        {
            DeviceTree tree = new([], 40e9, Tunneled: true, TunnelCap: Tunnel40);
            Assert.Equal(32e9, tree.BitsOf(Device(@"PCI\VEN_144D&DEV_A80C\1", link: Pcie4x4))!.Value, 1e-3);
        }

        [Fact]
        public void TierOf_colours_by_the_link_or_says_unknown()
        {
            DeviceTree tree = new([], 480e6);
            Assert.Equal("3", tree.TierOf(Device(@"USB\VID_1\1", link: Usb10)));
            Assert.Equal("1", tree.TierOf(Device(@"USB\ROOT_HUB\1", "Root hub")));
            Assert.Equal("unknown", tree.TierOf(Device(@"USB\VID_1\2")));
        }

        [Fact]
        public void Below_hands_down_the_children_and_this_link()
        {
            UsbDevice child = Device(@"USB\VID_1\child");
            UsbDevice hub = Device(@"USB\VID_2\hub", "Hub", link: Usb10, children: [child]);
            DeviceTree tree = new([hub], 40e9, Tunneled: true, TunnelCap: Tunnel40);

            DeviceTree below = tree.Below(hub);

            Assert.Equal([child], below.Devices);
            Assert.Equal(10e9, below.ParentBits);
            Assert.True(below.Tunneled);
            Assert.Same(Tunnel40, below.TunnelCap);
        }

        [Fact]
        public void Below_a_root_hub_keeps_the_controller_link()
        {
            UsbDevice rootHub = Device(@"USB\ROOT_HUB30\4&1", "Root hub", children: [Device(@"USB\VID_1\1")]);
            Assert.Equal(5e9, new DeviceTree([rootHub], 5e9).Below(rootHub).ParentBits);
        }

        [Fact]
        public void Below_a_device_without_a_link_is_unknown()
        {
            UsbDevice composite = Device(@"USB\VID_1\1", children: [Device(@"USB\VID_1&MI_00\1")]);
            Assert.Null(new DeviceTree([composite], 5e9).Below(composite).ParentBits);
        }

        [Fact]
        public void CountDevices_counts_everything_but_root_hubs()
        {
            UsbDevice[] tree =
            [
                Device(@"USB\ROOT_HUB30\1", "Root hub", children:
                [
                    Device(@"USB\VID_2109\hub", "Hub", children:
                    [
                        Device(@"USB\VID_046D\kb"),
                        Device(@"USB\VID_046D\mouse"),
                    ]),
                    Device(@"USB\VID_0BDA\eth"),
                ]),
                Device(@"USB\ROOT_HUB\2", "Root hub"),
            ];

            Assert.Equal(4, IndexModel.CountDevices(tree));
            Assert.Equal(0, IndexModel.CountDevices([]));
        }
    }
}
