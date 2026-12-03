namespace TBT5Star.Tests
{
    public class DeviceClassifierTests
    {
        private static DeviceCategory Guess(string name, string deviceClass = "USB", string service = "", bool isController = false, params string[] roles) =>
            DeviceClassifier.Guess(name, deviceClass, service, isController, roles);

        [Theory]
        [InlineData(DeviceCategory.Computer, "icon-computer")]
        [InlineData(DeviceCategory.Usb, "icon-usb")]
        [InlineData(DeviceCategory.Gpu, "icon-gpu")]
        [InlineData(DeviceCategory.Smartcard, "icon-smartcard")]
        public void IconId_is_the_lower_case_category(DeviceCategory category, string expected) =>
            Assert.Equal(expected, category.IconId());

        [Fact]
        public void A_controller_is_a_controller_whatever_its_name() =>
            Assert.Equal(DeviceCategory.Controller, Guess("Logitech Keyboard", "USB", "usbhub", isController: true));

        [Theory]
        [InlineData("CalDigit TS5 Plus", DeviceCategory.Dock)]
        [InlineData("USB4 Device Router", DeviceCategory.Dock)]
        [InlineData("LG UltraFine Display", DeviceCategory.Display)]
        [InlineData("Studio Display", DeviceCategory.Display)]
        public void A_usb4_device_router_is_a_dock_or_a_display(string name, DeviceCategory expected) =>
            Assert.Equal(expected, Guess(name, "USB4", "Usb4DeviceRouter"));

        [Theory]
        [InlineData("Generic SuperSpeed USB Hub", "USBHUB3", DeviceCategory.Hub)]
        [InlineData("Generic USB Hub", "usbhub", DeviceCategory.Hub)]
        [InlineData("Dell WD19 Dock", "USBHUB3", DeviceCategory.Dock)]
        public void A_hub_is_a_hub_unless_it_says_dock(string name, string service, DeviceCategory expected) =>
            Assert.Equal(expected, Guess(name, "USB", service));

        [Fact]
        public void The_display_class_is_a_graphics_card() =>
            Assert.Equal(DeviceCategory.Gpu, Guess("NVIDIA GeForce RTX 4090", "Display", "nvlddmkm"));

        [Theory]
        [InlineData("SCSIAdapter", "stornvme")]
        [InlineData("USB", "USBSTOR")]
        [InlineData("SCSIAdapter", "UASPStor")]
        [InlineData("DiskDrive", "disk")]
        public void Storage_drivers_mean_storage(string deviceClass, string service) =>
            Assert.Equal(DeviceCategory.Storage, Guess("Some Adapter", deviceClass, service));

        [Theory]
        [InlineData("YubiKey 5 NFC", DeviceCategory.Key)]
        [InlineData("Synaptics Fingerprint Reader", DeviceCategory.Fingerprint)]
        [InlineData("Microsoft Usbccid Smartcard Reader (WUDF)", DeviceCategory.Smartcard)]
        [InlineData("Logitech G915", DeviceCategory.Keyboard)]
        [InlineData("G815 RGB MECHANICAL GAMING KEYBOARD", DeviceCategory.Keyboard)]
        [InlineData("G502 HERO", DeviceCategory.Mouse)]
        [InlineData("PRO X SUPERLIGHT", DeviceCategory.Mouse)]
        [InlineData("Logitech G733 Gaming Headset", DeviceCategory.Headset)]
        [InlineData("Jabra Evolve2 65", DeviceCategory.Headset)]
        [InlineData("Logitech BRIO", DeviceCategory.Camera)]
        [InlineData("Xbox Wireless Controller", DeviceCategory.Gamepad)]
        [InlineData("Realtek USB GbE Family Controller", DeviceCategory.Network)]
        [InlineData("Apple iPhone", DeviceCategory.Phone)]
        [InlineData("Samsung Portable SSD T7", DeviceCategory.Storage)]
        [InlineData("Focusrite Scarlett 2i2", DeviceCategory.Audio)]
        [InlineData("Silicon Labs CP210x USB to UART Bridge", DeviceCategory.Serial)]
        [InlineData("Intel Wireless Bluetooth", DeviceCategory.Bluetooth)]
        public void The_product_name_says_what_it_is(string name, DeviceCategory expected) =>
            Assert.Equal(expected, Guess(name));

        [Fact]
        public void The_name_beats_the_roles()
        {
            // A webcam also has a microphone; a headset also has HID buttons.
            Assert.Equal(DeviceCategory.Camera, Guess("Logitech BRIO", "USB", "", false, "audio", "camera"));
            Assert.Equal(DeviceCategory.Headset, Guess("Jabra Link 380", "USB", "", false, "keyboard", "audio"));
        }

        [Theory]
        [InlineData(DeviceCategory.Keyboard, "keyboard")]
        [InlineData(DeviceCategory.Mouse, "mouse")]
        [InlineData(DeviceCategory.Camera, "keyboard", "camera")]   // roles are tried in a fixed order, not as listed
        [InlineData(DeviceCategory.Audio, "mouse", "audio")]
        [InlineData(DeviceCategory.Usb)]
        [InlineData(DeviceCategory.Usb, "something else")]
        public void A_generic_name_falls_back_on_the_roles(DeviceCategory expected, params string[] roles) =>
            Assert.Equal(expected, Guess("USB Input Device", "USB", "HidUsb", false, roles));
    }
}
