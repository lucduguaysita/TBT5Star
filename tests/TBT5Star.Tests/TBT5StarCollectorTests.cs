using static TBT5Star.Tests.TestData;

namespace TBT5Star.Tests
{
    /// <summary>TBT5StarCollector.cs: the pure helpers and the text report (not the device tree walk itself).</summary>
    public class TBT5StarCollectorTests
    {
        [Theory]
        [InlineData(@"USB\VID_046D&PID_C547&LAMPARRAY\8&1&0_SLOT00", true)]
        [InlineData(@"usb\vid_046d&pid_c547&lamparray\8&1&0_slot06", true)]
        [InlineData(@"USB\VID_046D&PID_C547\5&1", false)]
        [InlineData(@"USB\VID_046D&PID_C547&MI_02\7&1", false)]
        public void IsLightingEndpoint_spots_dynamic_lighting_lamp_arrays(string instanceId, bool expected) =>
            Assert.Equal(expected, TBT5StarCollector.IsLightingEndpoint(instanceId));

        [Theory]
        [InlineData("", "USB Composite Device", "USB Composite Device")]   // nothing from the device
        [InlineData("Logitech BRIO", "USB Composite Device", "Logitech BRIO")]
        [InlineData("USB Receiver", "G915 X LIGHTSPEED", "G915 X LIGHTSPEED")]
        [InlineData("USB Receiver", "USB Composite Device", "USB Receiver")]
        [InlineData("USB Receiver", "HID-compliant mouse", "USB Receiver")]
        [InlineData("USB Receiver", "Generic USB Hub", "USB Receiver")]
        [InlineData("USB Receiver", "", "USB Receiver")]
        [InlineData("Wireless Receiver", "MX Master 3", "MX Master 3")]
        [InlineData("Unifying Receiver", "MX Master 3", "Unifying Receiver")]  // says more than "Receiver"
        public void PickName_prefers_what_the_device_reports_unless_it_is_generic(string bus, string pnp, string expected) =>
            Assert.Equal(expected, TBT5StarCollector.PickName(bus, pnp));

        [Fact]
        public void WriteText_of_a_failed_report_is_the_error()
        {
            StringWriter output = new();
            TBT5StarCollector.WriteText(new UsbReport([], [], DateTimeOffset.UnixEpoch, "Access denied"), output);
            Assert.Equal("Access denied" + Environment.NewLine, output.ToString());
        }

        [Fact]
        public void WriteText_draws_each_generation_as_a_tree()
        {
            UsbDevice keyboard = Device(@"USB\VID_046D\kb", name: "Keyboard", roles: ["keyboard"], link: new LinkSpeed(480e6 / 8, "USB 2.0 (480 Mbit/s)"));
            UsbDevice mouse = Device(@"USB\VID_046D\mouse", name: "Mouse");
            UsbDevice hub = Device(@"USB\VID_2109\hub", "Hub", "VIA Labs hub", children: [keyboard, mouse]);
            UsbController usb3 = new(UsbGeneration.Usb3, "Intel xHCI", "PCI\\1", false, [hub]);
            UsbController dock = new(UsbGeneration.Usb3, "Dock xHCI", "PCI\\2", true, []);
            UsbReport report = new([usb3, dock], [], DateTimeOffset.UnixEpoch, null);

            StringWriter output = new();
            TBT5StarCollector.WriteText(report, output);
            string[] lines = output.ToString().Split(Environment.NewLine);

            Assert.Contains("USB4 / THUNDERBOLT HOST ROUTERS", lines);
            Assert.Contains("USB 3.X CONTROLLERS", lines);
            Assert.Contains("===================", lines);
            Assert.Contains("Intel xHCI", lines);
            Assert.Contains("Dock xHCI  (tunneled over USB4)", lines);
            Assert.Contains("`-- Hub: VIA Labs hub", lines);
            Assert.Contains("    +-- Device: Keyboard  [keyboard]  <USB 2.0 (480 Mbit/s), up to 60.0 MB/s>", lines);
            Assert.Contains("    `-- Device: Mouse", lines);
            Assert.Equal(4, lines.Count(l => l == "  (none found)"));   // USB4, USB 2, USB 1 and the tunneled PCIe list
        }
    }
}
