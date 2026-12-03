using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace TBT5Star
{
    /// <summary>The theoretical maximum of the link a device is connected with.</summary>
    /// <param name="BytesPerSecond">Theoretical maximum, per direction.</param>
    /// <param name="Label">What the link is, for people: "USB 3.2 Gen 2 (10 Gbit/s)", "PCIe 4.0 ×4".</param>
    public sealed record LinkSpeed(double BytesPerSecond, string Label)
    {
        public static LinkSpeed? Min(LinkSpeed? a, LinkSpeed? b) =>
            a is null ? b : b is null ? a : a.BytesPerSecond <= b.BytesPerSecond ? a : b;
    }

    /// <summary>
    /// Works out the negotiated link of a device: the speed a USB device connected at (asked of its hub,
    /// the same way USBView does it, no admin needed), the PCIe generation and lane count Windows reports
    /// for a PCIe device, and the USB4 version of a USB4 / Thunderbolt router.
    /// </summary>
    internal static partial class LinkSpeeds
    {
        private static readonly Guid HubInterface = new("f18a0e88-c30c-11d0-8815-00a0c906bed8");

        private const uint IoctlConnectionInfoEx = 0x220448;    // IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX
        private const uint IoctlConnectionInfoExV2 = 0x22045C;  // IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX_V2
        private const uint GenericWrite = 0x40000000;
        private const uint FileShareWrite = 0x2;
        private const uint OpenExisting = 3;
        private const uint CrSuccess = 0;

        /// <summary>Speed of the USB device on <paramref name="port"/> of the hub <paramref name="hubInstanceId"/>.</summary>
        public static LinkSpeed? ForUsbPort(string hubInstanceId, uint port)
        {
            if (port == 0 || !OperatingSystem.IsWindows() || HubPath(hubInstanceId) is not { } path)
            {
                return null;
            }

            using SafeFileHandle hub = CreateFileW(path, GenericWrite, FileShareWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (hub.IsInvalid)
            {
                return null;
            }

            // USB_NODE_CONNECTION_INFORMATION_EX (packed): ConnectionIndex @0, device descriptor @4 (18 bytes),
            // CurrentConfigurationValue @22, Speed @23 (0 low, 1 full, 2 high, 3 super).
            byte[] info = new byte[512];
            BitConverter.TryWriteBytes(info.AsSpan(0, 4), port);
            if (!DeviceIoControl(hub, IoctlConnectionInfoEx, info, (uint)info.Length, info, (uint)info.Length, out uint got, IntPtr.Zero) || got < 24)
            {
                return null;
            }

            byte speed = info[23];
            if (speed < 2)
            {
                return speed == 0
                    ? new LinkSpeed(1.5e6 / 8, "USB 1.x Low Speed (1.5 Mbit/s)")
                    : new LinkSpeed(12e6 / 8, "USB 1.x Full Speed (12 Mbit/s)");
            }

            // The legacy Speed field can say High Speed for a device running at SuperSpeed, so, like USBView, let the
            // V2 flags decide. USB_NODE_CONNECTION_INFORMATION_EX_V2: ConnectionIndex @0, Length @4,
            // SupportedUsbProtocols @8 (in: USB 1.1, 2.0 and 3.0 understood), Flags @12.
            byte[] v2 = new byte[16];
            BitConverter.TryWriteBytes(v2.AsSpan(0, 4), port);
            BitConverter.TryWriteBytes(v2.AsSpan(4, 4), (uint)v2.Length);
            BitConverter.TryWriteBytes(v2.AsSpan(8, 4), 0x7u);
            uint flags = DeviceIoControl(hub, IoctlConnectionInfoExV2, v2, (uint)v2.Length, v2, (uint)v2.Length, out uint gotV2, IntPtr.Zero)
                && gotV2 >= 16
                ? BitConverter.ToUInt32(v2, 12)
                : 0;
            bool super = (flags & 0x1) != 0 || speed >= 3;   // DeviceIsOperatingAtSuperSpeedOrHigher
            bool plus = (flags & 0x4) != 0;                  // DeviceIsOperatingAtSuperSpeedPlusOrHigher

            return plus ? new LinkSpeed(10e9 / 8, "USB 3.2 Gen 2 (10 Gbit/s)")
                : super ? new LinkSpeed(5e9 / 8, "USB 3.2 Gen 1 (5 Gbit/s)")
                : new LinkSpeed(480e6 / 8, "USB 2.0 (480 Mbit/s)");
        }

        /// <summary>A PCIe link from DEVPKEY_PciDevice_CurrentLinkSpeed (1 = 2.5 GT/s … 6 = 64 GT/s) and its lane count.</summary>
        public static LinkSpeed? ForPci(uint speedCode, uint width)
        {
            if (speedCode is < 1 or > 6 || width is < 1 or > 32)
            {
                return null;
            }

            double gigaTransfers = speedCode switch { 1 => 2.5, 2 => 5, 3 => 8, 4 => 16, 5 => 32, _ => 64 };
            double encoding = speedCode switch { <= 2 => 8.0 / 10, <= 5 => 128.0 / 130, _ => 242.0 / 256 };
            string version = speedCode switch { 1 => "1.0", 2 => "2.0", 3 => "3.0", 4 => "4.0", 5 => "5.0", _ => "6.0" };
            return new LinkSpeed(gigaTransfers * 1e9 * width * encoding / 8, $"PCIe {version} ×{width}");
        }

        /// <summary>
        /// A USB4 / Thunderbolt router's best possible link, from its name: "USB4 Router (2.0)" is USB4 version 2.
        /// What it actually negotiated comes from <see cref="ForUsb4Link"/>, when Windows provides it.
        /// </summary>
        public static LinkSpeed? ForUsb4Router(string name)
        {
            if (name.Contains("Thunderbolt", StringComparison.OrdinalIgnoreCase))
            {
                return new LinkSpeed(40e9 / 8, "Thunderbolt (40 Gbit/s)");
            }

            Match version = Usb4Version().Match(name);
            if (!version.Success)
            {
                return null;
            }

            return version.Groups[1].Value == "1"
                ? new LinkSpeed(40e9 / 8, "USB4 (40 Gbit/s)")
                : new LinkSpeed(80e9 / 8, "USB4 v2 (80 Gbit/s)");
        }

        /// <summary>
        /// Gbit/s per lane for a USB4 link-speed code, as the USB4 lane adapter registers (and the driver's device
        /// properties and trace events) give it: 0x8 Gen 2 (10), 0x4 Gen 3 (20), 0x2 Gen 4 (40). 0 if unknown.
        /// </summary>
        public static int Usb4LaneGbps(uint speedCode) => speedCode switch { 0x8 => 10, 0x4 => 20, 0x2 => 40, _ => 0 };

        /// <summary>The fastest per-lane speed in a USB4 "supported link speeds" mask (same bits as above). 0 if none.</summary>
        public static int Usb4FastestLaneGbps(uint supportedMask) =>
            (supportedMask & 0x2) != 0 ? 40 : (supportedMask & 0x4) != 0 ? 20 : (supportedMask & 0x8) != 0 ? 10 : 0;

        /// <summary>
        /// A USB4 router's negotiated upstream link, from the speed and width codes the USB4 driver puts on the
        /// device (width 0x1 one lane, 0x2 two lanes, 0x4 / 0x8 asymmetric: three lanes one way, one the other).
        /// <paramref name="deviceMax"/>, the device's own maximum, is mentioned when the link runs slower.
        /// </summary>
        public static LinkSpeed? ForUsb4Link(uint speedCode, uint widthCode, LinkSpeed? deviceMax)
        {
            int lane = Usb4LaneGbps(speedCode);
            if (lane == 0 || widthCode == 0)
            {
                return null;
            }

            if (widthCode is 0x4 or 0x8)
            {
                return new LinkSpeed(3 * lane * 1e9 / 8, $"USB4 asymmetric ({3 * lane} / {lane} Gbit/s)");
            }

            int lanes = widthCode == 0x1 ? 1 : 2;
            int total = lane * lanes;
            string label = $"USB4 {total} Gbit/s ({lanes} × {lane})";
            if (deviceMax is not null && deviceMax.BytesPerSecond > total * 1e9 / 8)
            {
                label += $", device supports {deviceMax.BytesPerSecond * 8 / 1e9:0} Gbit/s";
            }

            return new LinkSpeed(total * 1e9 / 8, label);
        }

        /// <summary>What a PCIe tunnel can carry over a USB4 link: about 80% of the link.</summary>
        public static LinkSpeed TunnelOver(LinkSpeed usb4) =>
            new(usb4.BytesPerSecond * 0.8, $"PCIe tunnel over {usb4.Label}");

        // Colour tiers of a link line, upper bounds in bit/s: the topo-speed-N classes in site.css.
        // Must match SPEED_TIERS and GEN_SPEED in topology.js.
        private static readonly double[] SpeedTiers = [12e6, 480e6, 5e9, 10e9, 20e9, double.PositiveInfinity];

        /// <summary>The colour tier ("0" slowest to "5" fastest, or "unknown") of a link of <paramref name="bitsPerSecond"/>.</summary>
        public static string SpeedTier(double? bitsPerSecond) =>
            bitsPerSecond is not { } bits ? "unknown" : Array.FindIndex(SpeedTiers, max => bits <= max * 1.01).ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>A controller's own link isn't measured: what its generation can do, in bit/s.</summary>
        public static double GenerationBits(UsbGeneration generation) => generation switch
        {
            UsbGeneration.Usb1 => 12e6,
            UsbGeneration.Usb2 => 480e6,
            UsbGeneration.Usb3 => 5e9,
            _ => 40e9,
        };

        public static string Format(LinkSpeed link)
        {
            double v = link.BytesPerSecond;
            string[] units = ["B/s", "KB/s", "MB/s", "GB/s"];
            int i = 0;
            while (v >= 1000 && i < units.Length - 1) { v /= 1000; i++; }
            return $"{v.ToString(v >= 100 ? "0" : v >= 10 ? "0.0" : "0.00", System.Globalization.CultureInfo.InvariantCulture)} {units[i]}";
        }

        private static string? HubPath(string hubInstanceId)
        {
            Guid guid = HubInterface;
            if (CM_Get_Device_Interface_List_SizeW(out uint length, in guid, hubInstanceId, 0) != CrSuccess || length <= 1)
            {
                return null;
            }

            char[] buffer = new char[length];
            if (CM_Get_Device_Interface_ListW(in guid, hubInstanceId, buffer, length, 0) != CrSuccess)
            {
                return null;
            }

            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        }

        [GeneratedRegex(@"\((\d)\.\d+\)")]
        private static partial Regex Usb4Version();

        [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_Interface_List_SizeW(out uint length, in Guid interfaceClass, string deviceId, uint flags);

        [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_Interface_ListW(in Guid interfaceClass, string deviceId, [Out] char[] buffer, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeFileHandle CreateFileW(
            string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
            uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle device, uint ioControlCode, [In] byte[] inBuffer, uint inBufferSize,
            [Out] byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
    }
}
