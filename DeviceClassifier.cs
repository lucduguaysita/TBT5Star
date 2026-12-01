using System.Text.RegularExpressions;

namespace TBT5Star
{
    /// <summary>What a device most likely is, used to pick its icon.</summary>
    public enum DeviceCategory
    {
        Usb,          // unknown: generic USB plug
        Computer,
        Controller,
        Hub,
        Dock,
        Keyboard,
        Mouse,
        Gamepad,
        Storage,
        Camera,
        Audio,
        Headset,
        Network,
        Bluetooth,
        Display,
        Gpu,
        Printer,
        Phone,
        Key,
        Fingerprint,
        Smartcard,
        Serial,
    }

    public static class DeviceCategoryExtensions
    {
        /// <summary>Id of the matching symbol in <c>_DeviceIcons.cshtml</c>.</summary>
        public static string IconId(this DeviceCategory category) => "icon-" + category.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Best-effort guess of what a device is, from the driver that runs it, the product
    /// name it reports, and the functions (roles) Windows found inside it.
    /// </summary>
    internal static class DeviceClassifier
    {
        // Product names are the most specific hint, so they're tried first, in this order:
        // e.g. a "Logitech BRIO" webcam also has audio, and a "Jabra headset" also has HID buttons.
        private static readonly (DeviceCategory Category, Regex Pattern)[] NameRules =
        [
            (DeviceCategory.Key, Pattern(@"yubikey|security key|\bfido|\bu2f\b|titan key|nitrokey")),
            (DeviceCategory.Fingerprint, Pattern(@"fingerprint")),
            (DeviceCategory.Smartcard, Pattern(@"smart ?card|\bccid\b")),
            // Logitech G model numbers say what they are by their middle digit: G915/G815/G715 keyboards,
            // G502/G305/G703 mice, G733/G935 headsets. Their LIGHTSPEED receivers carry the same name.
            (DeviceCategory.Keyboard, Pattern(@"^\s*(logitech\s+)?g\d1\d\b")),
            (DeviceCategory.Mouse, Pattern(@"^\s*(logitech\s+)?g\d0\d\b|superlight")),
            (DeviceCategory.Headset, Pattern(@"^\s*(logitech\s+)?g\d3\d\b")),
            (DeviceCategory.Headset, Pattern(@"headset|headphone|earbud|airpods|jabra|plantronics|\bpoly\b|arctis|hyperx cloud")),
            (DeviceCategory.Camera, Pattern(@"webcam|camera|\bcam\b|\bbrio\b|\bc9\d\d\b|facetime|kiyo")),
            (DeviceCategory.Gamepad, Pattern(@"xbox|gamepad|joystick|dualsense|dualshock|game ?controller|wireless controller|\bjoy-?con")),
            (DeviceCategory.Keyboard, Pattern(@"keyboard|\bkbd\b")),
            (DeviceCategory.Mouse, Pattern(@"mouse|trackpad|trackball|mx master|\bmx anywhere")),
            (DeviceCategory.Phone, Pattern(@"iphone|\bipad\b|android|\bpixel\b|galaxy|\bphone\b|\bmtp\b")),
            (DeviceCategory.Printer, Pattern(@"printer|laserjet|deskjet|officejet|\bmfp\b|\bepson\b")),
            (DeviceCategory.Network, Pattern(@"ethernet|\blan\b|\bgbe\b|gigabit|network|\brtl81|\bax88|2\.5g|\bnic\b")),
            (DeviceCategory.Bluetooth, Pattern(@"bluetooth")),
            (DeviceCategory.Display, Pattern(@"billboard|monitor|display|\bdp alt")),
            (DeviceCategory.Storage, Pattern(@"flash|\bssd\b|\bdisk\b|\bdrive\b|storage|card reader|sandisk|nvme|\bt[579]\b|\bportable\b|\benclosure")),
            (DeviceCategory.Audio, Pattern(@"audio|speaker|\bdac\b|microphone|\bmic\b|\byeti\b|soundbar|\bsound\b|scarlett|focusrite")),
            (DeviceCategory.Serial, Pattern(@"serial|\buart\b|\bcp210|\bch34|\bftdi\b|\bttl\b")),
            (DeviceCategory.Dock, Pattern(@"\bdock")),
            (DeviceCategory.Hub, Pattern(@"\bhub\b")),
        ];

        // When the name says nothing useful ("USB Input Device"), fall back on what it does.
        private static readonly (string Role, DeviceCategory Category)[] RoleRules =
        [
            ("camera", DeviceCategory.Camera),
            ("audio", DeviceCategory.Audio),
            ("storage", DeviceCategory.Storage),
            ("network adapter", DeviceCategory.Network),
            ("Bluetooth radio", DeviceCategory.Bluetooth),
            ("portable device", DeviceCategory.Phone),
            ("printer", DeviceCategory.Printer),
            ("serial port", DeviceCategory.Serial),
            ("smart card reader", DeviceCategory.Smartcard),
            ("fingerprint reader", DeviceCategory.Fingerprint),
            ("display", DeviceCategory.Display),
            ("keyboard", DeviceCategory.Keyboard),
            ("mouse", DeviceCategory.Mouse),
        ];

        public static DeviceCategory Guess(
            string name, string deviceClass, string service, bool isController, IReadOnlyCollection<string> roles)
        {
            // The driver is the most reliable signal for infrastructure.
            if (isController)
            {
                return DeviceCategory.Controller;
            }

            if (Is(service, "Usb4DeviceRouter"))
            {
                return NameIs(name, DeviceCategory.Display) ? DeviceCategory.Display : DeviceCategory.Dock;
            }

            if (Is(service, "USBHUB3") || Is(service, "usbhub"))
            {
                return NameIs(name, DeviceCategory.Dock) ? DeviceCategory.Dock : DeviceCategory.Hub;
            }

            if (Is(deviceClass, "Display"))
            {
                return DeviceCategory.Gpu;
            }

            if (Is(service, "stornvme") || Is(service, "USBSTOR") || Is(service, "UASPStor") || Is(deviceClass, "DiskDrive"))
            {
                return DeviceCategory.Storage;
            }

            foreach ((DeviceCategory category, Regex pattern) in NameRules)
            {
                if (pattern.IsMatch(name))
                {
                    return category;
                }
            }

            foreach ((string role, DeviceCategory category) in RoleRules)
            {
                if (roles.Contains(role))
                {
                    return category;
                }
            }

            return DeviceCategory.Usb;
        }

        private static bool NameIs(string name, DeviceCategory category) =>
            NameRules.Any(r => r.Category == category && r.Pattern.IsMatch(name));

        private static bool Is(string value, string expected) =>
            string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);

        private static Regex Pattern(string pattern) =>
            new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }
}
