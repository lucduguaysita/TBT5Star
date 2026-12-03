using static TBT5Star.Tests.TestData;

namespace TBT5Star.Tests
{
    public class DisplaysTests
    {
        private const string IntelHost = @"PCI\VEN_8086&DEV_7EC2&SUBSYS_00000000&REV_10\3&11583659&0&68";
        private const string AmdHost = @"PCI\VEN_1022&DEV_1668&SUBSYS_00000000&REV_00\3&2&0&41";
        private const string Dock = @"USB4\VID_8087&PID_5786\6&1";
        private const string Dock2 = @"USB4\VID_2188&PID_0001\6&2";

        [Theory]
        [InlineData(@"\\?\DISPLAY#GSM9E9D#5&164e7237&0&UID8453#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", @"DISPLAY\GSM9E9D\5&164e7237&0&UID8453")]
        [InlineData(@"\\?\PCI#VEN_8086&DEV_7D67&SUBSYS_0B341028&REV_08#3&11583659&0&10#{5b45201d-f2f2-4f3b-85bb-30ff1f953599}",
                    @"PCI\VEN_8086&DEV_7D67&SUBSYS_0B341028&REV_08\3&11583659&0&10")]
        [InlineData(@"\\?\DISPLAY#GSM9E9D#5&1", @"DISPLAY\GSM9E9D\5&1")]
        public void InstanceIdFromPath_turns_an_interface_path_into_an_instance_id(string path, string expected) =>
            Assert.Equal(expected, Displays.InstanceIdFromPath(path));

        [Theory]
        [InlineData("")]
        [InlineData(@"DISPLAY#GSM9E9D#5&1#{guid}")]
        [InlineData(@"\\.\DISPLAY#GSM9E9D#5&1#{guid}")]
        [InlineData(@"\\?\DISPLAY#GSM9E9D")]
        public void InstanceIdFromPath_rejects_other_strings(string path) =>
            Assert.Null(Displays.InstanceIdFromPath(path));

        [Theory]
        [InlineData(DisplayMonitor.DisplayPortUsbTunnel, true, true, "DisplayPort over USB4 / Thunderbolt")]
        [InlineData(DisplayMonitor.DisplayPortExternal, false, true, "DisplayPort")]
        [InlineData(5u, false, false, "HDMI")]
        [InlineData(11u, false, false, "built-in (eDP)")]
        [InlineData(0x80000000u, false, false, "built-in")]
        [InlineData(99u, false, false, "connection type 99")]
        public void Connection_types(uint connection, bool known, bool maybe, string text)
        {
            DisplayMonitor m = Monitor("X", connection);
            Assert.Equal(known, m.KnownTunneled);
            Assert.Equal(maybe, m.MaybeTunneled);
            Assert.Equal(text, m.ConnectionText);
        }

        [Fact]
        public void ModeText_is_empty_when_the_mode_is_unknown()
        {
            using (InvariantCulture())
            {
                Assert.Equal("2560 × 1440 at 144 Hz", Monitor("X", 10).ModeText);
                Assert.Equal("3840 × 2160 at 59.94 Hz", (Monitor("X", 10) with { Width = 3840, Height = 2160, RefreshHz = 59.94 }).ModeText);
                Assert.Equal(string.Empty, (Monitor("X", 10) with { Width = 0 }).ModeText);
            }
        }

        [Fact]
        public void Without_the_trace_only_monitors_windows_calls_tunneled_are_placed()
        {
            DisplayMonitor tunneled = Monitor("A", DisplayMonitor.DisplayPortUsbTunnel);
            DisplayMonitor dp = Monitor("B", DisplayMonitor.DisplayPortExternal);

            var result = Displays.MatchToDocks([tunneled, dp], null, [IntelHost]);

            Assert.Equal([Displays.UnknownDock], result.Keys);
            Assert.Equal([tunneled], result[Displays.UnknownDock]);
        }

        [Fact]
        public void Without_the_trace_and_no_tunneled_monitor_nothing_is_placed() =>
            Assert.Empty(Displays.MatchToDocks([Monitor("B", DisplayMonitor.DisplayPortExternal)], null, [IntelHost]));

        [Fact]
        public void Without_display_tunnels_nothing_is_placed()
        {
            var result = Displays.MatchToDocks([Monitor("A", DisplayMonitor.DisplayPortUsbTunnel)], [Link(Dock)], [IntelHost]);
            Assert.Empty(result);
        }

        [Fact]
        public void A_plain_displayport_monitor_on_the_processors_graphics_is_the_tunneled_one()
        {
            DisplayMonitor onIntel = Monitor("A", DisplayMonitor.DisplayPortExternal, 0x8086);
            DisplayMonitor hdmiOnIntel = Monitor("B", 5, 0x8086);
            DisplayMonitor onNvidia = Monitor("C", DisplayMonitor.DisplayPortExternal, 0x10DE);

            var result = Displays.MatchToDocks([onIntel, hdmiOnIntel, onNvidia], [Link(Dock, displayTunnels: 1)], [IntelHost]);

            Assert.Equal([onIntel], result[Dock]);
            Assert.Single(result);
            Assert.True(result.ContainsKey(Dock.ToLowerInvariant()));   // looked up like instance ids: ignoring case
        }

        [Fact]
        public void An_amd_usb4_controller_is_fed_by_amd_graphics()
        {
            // AMD's processors are vendor 0x1022, their graphics 0x1002 (ATI).
            DisplayMonitor onAmd = Monitor("A", DisplayMonitor.DisplayPortExternal, 0x1002);
            var result = Displays.MatchToDocks([onAmd], [Link(Dock, displayTunnels: 1)], [AmdHost]);
            Assert.Equal([onAmd], result[Dock]);
        }

        [Fact]
        public void A_known_tunneled_monitor_on_other_graphics_still_counts()
        {
            DisplayMonitor onNvidia = Monitor("A", DisplayMonitor.DisplayPortUsbTunnel, 0x10DE);
            var result = Displays.MatchToDocks([onNvidia], [Link(Dock, displayTunnels: 1)], [IntelHost]);
            Assert.Equal([onNvidia], result[Dock]);
        }

        [Fact]
        public void Too_many_candidates_fall_back_to_the_ones_windows_calls_tunneled()
        {
            DisplayMonitor known = Monitor("A", DisplayMonitor.DisplayPortUsbTunnel);
            DisplayMonitor motherboardPort = Monitor("B", DisplayMonitor.DisplayPortExternal);

            var result = Displays.MatchToDocks([known, motherboardPort], [Link(Dock, displayTunnels: 1)], [IntelHost]);

            Assert.Equal([known], result[Dock]);
            Assert.Single(result);
        }

        [Fact]
        public void Too_many_candidates_and_none_known_places_nothing()
        {
            DisplayMonitor a = Monitor("A", DisplayMonitor.DisplayPortExternal);
            DisplayMonitor b = Monitor("B", DisplayMonitor.DisplayPortExternal);
            Assert.Empty(Displays.MatchToDocks([a, b], [Link(Dock, displayTunnels: 1)], [IntelHost]));
        }

        [Fact]
        public void Too_few_known_monitors_are_placed_behind_an_unknown_dock()
        {
            DisplayMonitor known = Monitor("A", DisplayMonitor.DisplayPortUsbTunnel);
            var result = Displays.MatchToDocks([known], [Link(Dock, displayTunnels: 2)], [IntelHost]);
            Assert.Equal([known], result[Displays.UnknownDock]);
            Assert.Single(result);
        }

        [Fact]
        public void Monitors_on_two_docks_cannot_be_told_apart()
        {
            DisplayMonitor a = Monitor("A", DisplayMonitor.DisplayPortExternal);
            DisplayMonitor b = Monitor("B", DisplayMonitor.DisplayPortExternal);

            var result = Displays.MatchToDocks([a, b], [Link(Dock, displayTunnels: 1), Link(Dock2, displayTunnels: 1)], [IntelHost]);

            Assert.Equal([a, b], result[Displays.UnknownDock]);
            Assert.Single(result);
        }
    }
}
