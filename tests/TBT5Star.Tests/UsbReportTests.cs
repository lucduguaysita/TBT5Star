namespace TBT5Star.Tests
{
    public class UsbReportTests
    {
        private static UsbDevice Device(string instanceId, string kind = "Device") =>
            new(kind, "Name", instanceId, [], [], DeviceCategory.Usb, []);

        [Theory]
        [InlineData(@"USB\VID_046D&PID_C547&MI_00\7&1A2B3C4D&0&0000", true)]
        [InlineData(@"USB\VID_046D&PID_C547&mi_02\7&1A2B3C4D&0&0002", true)]
        [InlineData(@"USB\VID_046D&PID_C547\5&123&0&3", false)]
        [InlineData(@"PCI\VEN_8086&DEV_5782&SUBSYS_00000000&REV_02\3&11583659&0&40", false)]
        public void IsInterface_is_true_only_for_one_function_of_a_device(string instanceId, bool expected) =>
            Assert.Equal(expected, Device(instanceId).IsInterface);

        [Theory]
        [InlineData("Root hub")]
        [InlineData("USB4 root router")]
        [InlineData("PCIe bridge")]
        public void Infrastructure_kinds_are_pass_through(string kind) =>
            Assert.True(Device(@"USB\ROOT_HUB30\4&1&0&0", kind).IsPassThrough);

        [Theory]
        [InlineData(@"USB\VID_0BDA&PID_8153&MI_00\7&1&0&0000")]
        [InlineData(@"USBSTOR\Disk&Ven_Samsung&Prod_PSSD_T7\1234&0")]
        [InlineData(@"usbstor\Disk&Ven_Samsung&Prod_PSSD_T7\1234&0")]
        [InlineData(@"SCSI\Disk&Ven_NVMe&Prod_Samsung_SSD_990\5&1&0&000000")]
        public void Interfaces_and_disk_objects_are_pass_through(string instanceId) =>
            Assert.True(Device(instanceId).IsPassThrough);

        [Theory]
        [InlineData("Hub", @"USB\VID_2109&PID_0817\6&1&0&1")]
        [InlineData("USB4 / Thunderbolt router", @"USB4\VID_8087&PID_5786\5&1&0&0")]
        [InlineData("Device", @"PCI\VEN_144D&DEV_A80C&SUBSYS_A801144D&REV_00\6&1&0&0")]
        [InlineData("Device", @"USB\VID_046D&PID_085E\ABC")]
        public void Things_you_can_hold_are_not_pass_through(string kind, string instanceId) =>
            Assert.False(Device(instanceId, kind).IsPassThrough);

        [Theory]
        [InlineData(UsbGeneration.Usb1, "USB 1.x controller")]
        [InlineData(UsbGeneration.Usb2, "USB 2.0 controller")]
        [InlineData(UsbGeneration.Usb3, "USB 3.x controller")]
        [InlineData(UsbGeneration.Usb4, "USB4 / Thunderbolt host router")]
        [InlineData((UsbGeneration)0, "USB controller")]
        public void Controller_label_names_the_generation(UsbGeneration generation, string expected)
        {
            Assert.Equal(expected, UsbController.LabelFor(generation));
            Assert.Equal(expected, new UsbController(generation, "x", "id", false, []).Label);
        }
    }
}
