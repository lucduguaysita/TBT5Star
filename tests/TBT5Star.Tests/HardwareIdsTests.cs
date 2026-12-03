namespace TBT5Star.Tests
{
    /// <summary>HardwareIds.cs, against the usb.ids and pci.ids embedded in the app.</summary>
    public class HardwareIdsTests
    {
        [Theory]
        [InlineData(@"USB\VID_04E8&PID_4001\SN", "Samsung PSSD T7")]
        [InlineData(@"USB\VID_046D&PID_C547\1", "G915 X LIGHTSPEED")]
        [InlineData(@"PCI\VEN_8086&DEV_7EC2\3&1", "Intel(R) USB 3.20 eXtensible Host Controller")]
        public void A_descriptive_windows_name_is_kept(string instanceId, string windowsName) =>
            Assert.Equal(windowsName, HardwareIds.Describe(instanceId, windowsName));

        [Theory]
        [InlineData(@"USB\ROOT_HUB30\4&1&0&0", "USB Root Hub (USB 3.0)")]
        [InlineData(@"SWD\something", "Generic USB Hub")]
        [InlineData(@"SWD\something", "")]
        public void Without_vendor_and_device_ids_the_windows_name_is_kept(string instanceId, string windowsName) =>
            Assert.Equal(windowsName, HardwareIds.Describe(instanceId, windowsName));

        [Fact]
        public void An_unknown_vendor_keeps_the_windows_name() =>
            Assert.Equal("USB Composite Device", HardwareIds.Describe(@"USB\VID_DEAD&PID_BEEF\1", "USB Composite Device"));

        [Fact]
        public void A_known_usb_product_gets_vendor_and_product()
        {
            // 0BDA "Realtek Semiconductor Corp." shortened to "Realtek"; 8153 "RTL8153 Gigabit Ethernet Adapter".
            Assert.Equal("Realtek RTL8153 Gigabit Ethernet Adapter",
                HardwareIds.Describe(@"USB\VID_0BDA&PID_8153\000001", "USB Composite Device"));
        }

        [Fact]
        public void A_product_name_that_already_starts_with_the_vendor_is_not_repeated() =>
            Assert.Equal("Logitech USB Microphone", HardwareIds.Describe(@"USB\VID_046D&PID_0A03\1", "USB Composite Device"));

        [Theory]
        [InlineData(@"PCI\VEN_8086&DEV_7EC2&SUBSYS_00000000&REV_10\3&11583659&0&68", "USB4(TM) Host Router (Microsoft)",
                    "Intel Core Ultra 200 Series Processors Thunderbolt DMA0")]
        [InlineData(@"pci\ven_8086&dev_15ef\7&1", "PCI Express Upstream Switch Port",
                    "Intel JHL7440 Thunderbolt 3 Bridge [Titan Ridge DD 2018]")]
        [InlineData(@"PCI\VEN_1022&DEV_1668\3&2", "USB4 Host Router",
                    "AMD Pink Sardine USB4/Thunderbolt NHI controller #1")]   // "Advanced Micro Devices, Inc. [AMD]" -> "AMD"
        public void A_known_pci_device_gets_vendor_and_device(string instanceId, string windowsName, string expected) =>
            Assert.Equal(expected, HardwareIds.Describe(instanceId, windowsName));

        [Fact]
        public void A_known_vendor_with_an_unknown_product_is_added_to_the_windows_name()
        {
            // usb.ids lists VIA Labs (2109) but not its 0817 hub.
            Assert.Equal("Generic SuperSpeed USB Hub (VIA Labs)",
                HardwareIds.Describe(@"USB\VID_2109&PID_0817\5&1", "Generic SuperSpeed USB Hub"));
            Assert.Equal("VIA Labs", HardwareIds.Describe(@"USB\VID_2109&PID_0817\5&1", ""));
        }

        [Theory]
        [InlineData("USB Composite Device")]
        [InlineData("USB Input Device")]
        [InlineData("USB Receiver")]
        [InlineData("Generic USB Hub")]
        [InlineData("USB 3.0 Hub")]
        [InlineData("SuperSpeed USB Hub")]
        [InlineData("USB Mass Storage Device")]
        [InlineData("USB Attached SCSI (UAS) Mass Storage Device")]
        [InlineData("PCI Express Downstream Switch Port")]
        [InlineData("PCI Express Root Port")]
        [InlineData("PCI-to-PCI Bridge")]
        [InlineData("PCI Device")]
        [InlineData("USB xHCI Compliant Host Controller")]
        [InlineData("USB4 Device Router (Microsoft)")]
        public void Names_windows_gives_from_the_driver_are_replaced(string windowsName) =>
            Assert.Equal("Realtek RTL8153 Gigabit Ethernet Adapter", HardwareIds.Describe(@"USB\VID_0BDA&PID_8153\1", windowsName));
    }
}
