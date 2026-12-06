using System.Globalization;

namespace TBT5Star.Tests
{
    /// <summary>Small builders for the synthetic devices, links and reports the tests feed the app's logic.</summary>
    internal static class TestData
    {
        public static UsbDevice Device(
            string instanceId,
            string kind = "Device",
            string name = "",
            DeviceCategory category = DeviceCategory.Usb,
            LinkSpeed? link = null,
            IReadOnlyList<UsbDevice>? children = null,
            IReadOnlyList<MeterSource>? meters = null,
            IReadOnlyList<string>? roles = null,
            string? windowsName = null,
            int problem = 0,
            Guid? container = null) =>
            new(kind, name, instanceId, roles ?? [], children ?? [], category, meters ?? [], link, windowsName, problem, container);

        public static UsbController Controller(
            UsbGeneration generation, string instanceId, params UsbDevice[] devices) =>
            new(generation, $"{generation} controller", instanceId, false, devices);

        public static UsbReport Report(IReadOnlyList<UsbController> controllers, IReadOnlyList<UsbDevice>? tunneled = null) =>
            new(controllers, tunneled ?? [], DateTimeOffset.UnixEpoch, null);

        public static LinkSpeed Gbps(double gbps, string label) => new(gbps * 1e9 / 8, label);

        public static Usb4Link Link(
            string instanceId = @"USB4\VID_8087&PID_5786\6&1",
            int laneGbps = 20,
            int lanes = 2,
            bool asymmetric = false,
            int upstreamMax = 20,
            int deviceMax = 20,
            bool? cableAsymmetric = null,
            bool? cableClx = null,
            int retimers = 0,
            bool tbt3 = false,
            uint cableUsb4Version = 0,
            ulong errors = 0,
            uint? cableInfo = null,
            int displayTunnels = 0,
            double? displayReserved = null,
            double? displayAvailable = null) =>
            new(instanceId, "Dock", laneGbps, lanes, asymmetric, upstreamMax, deviceMax, cableAsymmetric, cableClx, retimers,
                tbt3, cableUsb4Version, errors, cableInfo, null, displayTunnels, displayReserved, displayAvailable);

        public static DisplayMonitor Monitor(string id, uint connection, uint adapterVendor = 0x8086) =>
            new($@"DISPLAY\{id}\5&1&0&UID1", id, adapterVendor, @"PCI\VEN_8086&DEV_7D67\3&1", connection, 2560, 1440, 144);

        /// <summary>Runs the test body with the invariant culture, for text the app formats with the current one.</summary>
        public static IDisposable InvariantCulture()
        {
            CultureInfo previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            return new Restore(() => CultureInfo.CurrentCulture = previous);
        }

        private sealed class Restore(Action undo) : IDisposable
        {
            public void Dispose() => undo();
        }
    }
}
