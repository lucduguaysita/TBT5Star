using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace TBT5Star
{
    /// <summary>One active monitor, as Windows' display configuration describes it.</summary>
    /// <param name="InstanceId">The monitor's device instance id ("DISPLAY\GSM9E9D\5&amp;…&amp;UID8453").</param>
    /// <param name="Name">The monitor's own name from its EDID ("LG ULTRAGEAR"), or its id when it has none.</param>
    /// <param name="AdapterVendorId">PCI vendor of the graphics adapter driving it (0x8086 Intel, 0x10DE NVIDIA…).</param>
    /// <param name="AdapterInstanceId">That adapter's device instance id.</param>
    /// <param name="Connection">How the graphics adapter says it is connected (DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY).</param>
    public sealed record DisplayMonitor(
        string InstanceId,
        string Name,
        uint AdapterVendorId,
        string AdapterInstanceId,
        uint Connection,
        int Width,
        int Height,
        double RefreshHz)
    {
        public const uint DisplayPortExternal = 10;
        public const uint DisplayPortUsbTunnel = 18;

        /// <summary>Windows itself says the picture goes through a USB4 / Thunderbolt DisplayPort tunnel.</summary>
        public bool KnownTunneled => Connection == DisplayPortUsbTunnel;

        /// <summary>A DisplayPort output that could be a tunnel: some graphics drivers report a tunnel as plain DisplayPort.</summary>
        public bool MaybeTunneled => Connection is DisplayPortExternal or DisplayPortUsbTunnel;

        public string ModeText => Width > 0 ? $"{Width} × {Height} at {RefreshHz:0.##} Hz" : string.Empty;

        public string ConnectionText => Connection switch
        {
            0 => "VGA",
            4 => "DVI",
            5 => "HDMI",
            DisplayPortExternal => "DisplayPort",
            11 => "built-in (eDP)",
            15 => "Miracast",
            DisplayPortUsbTunnel => "DisplayPort over USB4 / Thunderbolt",
            0x80000000 => "built-in",
            _ => $"connection type {Connection}",
        };
    }

    /// <summary>
    /// Reads the active monitors from Windows' display configuration (QueryDisplayConfig), which needs no
    /// administrator rights. Windows lists monitors under the graphics adapter, never under the USB4 dock whose
    /// socket they are plugged into: <see cref="UsbTopology"/> matches them to docks using the USB4 driver's tunnels.
    /// </summary>
    public static partial class Displays
    {
        private const uint QdcOnlyActivePaths = 0x2;
        private const int ErrorSuccess = 0;
        private const int PathSize = 72;
        private const int ModeSize = 64;
        private const uint ModeTypeTarget = 2;
        private const uint GetTargetName = 2;
        private const uint GetAdapterName = 4;

        public static IReadOnlyList<DisplayMonitor> Read()
        {
            if (!OperatingSystem.IsWindows())
            {
                return [];
            }

            try
            {
                return ReadCore();
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return [];
            }
        }

        private static List<DisplayMonitor> ReadCore()
        {
            byte[] paths, modes;
            uint pathCount, modeCount;
            int status;
            do
            {
                if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out pathCount, out modeCount) != ErrorSuccess)
                {
                    return [];
                }
                paths = new byte[pathCount * PathSize];
                modes = new byte[modeCount * ModeSize];
                status = QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            }
            while (status == 122); // ERROR_INSUFFICIENT_BUFFER: the configuration changed in between
            if (status != ErrorSuccess)
            {
                return [];
            }

            List<DisplayMonitor> monitors = [];
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pathCount; i++)
            {
                // DISPLAYCONFIG_PATH_INFO: sourceInfo (20 bytes), then targetInfo: adapterId @20, id @28,
                // modeInfoIdx @32, outputTechnology @36, … refreshRate @48 (numerator, denominator).
                ReadOnlySpan<byte> p = paths.AsSpan(i * PathSize, PathSize);
                long adapter = BitConverter.ToInt64(p[20..]);
                uint targetId = BitConverter.ToUInt32(p[28..]);
                uint modeIndex = BitConverter.ToUInt32(p[32..]);
                uint technology = BitConverter.ToUInt32(p[36..]);

                if (TargetName(adapter, targetId) is not { } target || !seen.Add(target.InstanceId))
                {
                    continue; // a cloned (mirrored) monitor is listed once per source
                }

                int width = 0, height = 0;
                double hz = 0;
                if (modeIndex < modeCount)
                {
                    // DISPLAYCONFIG_MODE_INFO: infoType @0, then the target mode's video signal info @16:
                    // pixelRate @16, hSyncFreq @24, vSyncFreq @32 (num, den), activeSize @40 (cx, cy).
                    ReadOnlySpan<byte> m = modes.AsSpan((int)modeIndex * ModeSize, ModeSize);
                    if (BitConverter.ToUInt32(m) == ModeTypeTarget)
                    {
                        hz = Rate(m[32..]);
                        width = (int)BitConverter.ToUInt32(m[40..]);
                        height = (int)BitConverter.ToUInt32(m[44..]);
                    }
                }

                if (hz == 0)
                {
                    hz = Rate(p[48..]); // the path's refresh rate, when the signal timing is left unspecified
                }

                (string adapterId, uint vendor) = AdapterName(adapter);
                monitors.Add(new DisplayMonitor(target.InstanceId, target.Name, vendor, adapterId, technology, width, height, hz));
            }
            return monitors;
        }

        // DISPLAYCONFIG_RATIONAL; 0xFFFFFFFE (DISPLAYCONFIG_..._UNSPECIFIED) or a zero denominator means not known.
        private static double Rate(ReadOnlySpan<byte> rational)
        {
            uint num = BitConverter.ToUInt32(rational), den = BitConverter.ToUInt32(rational[4..]);
            return den == 0 || num >= 0xFFFFFFFE || den >= 0xFFFFFFFE ? 0 : (double)num / den;
        }

        // DISPLAYCONFIG_TARGET_DEVICE_NAME: header (type, size, adapterId, id) @0, flags @20, outputTechnology @24,
        // edidManufactureId @28, edidProductCodeId @30, connectorInstance @32, friendly name @36 (64 chars),
        // monitor device path @164 (128 chars).
        private static (string InstanceId, string Name)? TargetName(long adapter, uint targetId)
        {
            byte[] request = Header(GetTargetName, 420, adapter, targetId);
            if (DisplayConfigGetDeviceInfo(request) != ErrorSuccess)
            {
                return null;
            }

            string friendly = Utf16(request, 36, 64);
            string path = Utf16(request, 164, 128);
            if (InstanceIdFromPath(path) is not { } id)
            {
                return null;
            }
            return (id, friendly.Length > 0 ? friendly : id.Split('\\').ElementAtOrDefault(1) ?? id);
        }

        // DISPLAYCONFIG_ADAPTER_NAME: header @0, adapter device path @20 (128 chars).
        private static (string InstanceId, uint VendorId) AdapterName(long adapter)
        {
            byte[] request = Header(GetAdapterName, 276, adapter, 0);
            if (DisplayConfigGetDeviceInfo(request) != ErrorSuccess)
            {
                return (string.Empty, 0);
            }

            string id = InstanceIdFromPath(Utf16(request, 20, 128)) ?? string.Empty;
            Match vendor = VendorPattern().Match(id);
            return (id, vendor.Success ? Convert.ToUInt32(vendor.Groups[1].Value, 16) : 0);
        }

        private static byte[] Header(uint type, int size, long adapter, uint id)
        {
            byte[] b = new byte[size];
            BitConverter.TryWriteBytes(b.AsSpan(0), type);
            BitConverter.TryWriteBytes(b.AsSpan(4), (uint)size);
            BitConverter.TryWriteBytes(b.AsSpan(8), adapter);
            BitConverter.TryWriteBytes(b.AsSpan(16), id);
            return b;
        }

        private static string Utf16(byte[] b, int offset, int chars)
        {
            string s = System.Text.Encoding.Unicode.GetString(b, offset, chars * 2);
            int end = s.IndexOf('\0');
            return end < 0 ? s : s[..end];
        }

        /// <summary>"\\?\DISPLAY#GSM9E9D#5&amp;164e7237&amp;0&amp;UID8453#{e6f07b5f-…}" → "DISPLAY\GSM9E9D\5&amp;164e7237&amp;0&amp;UID8453".</summary>
        internal static string? InstanceIdFromPath(string path)
        {
            if (!path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return null;
            }
            string[] parts = path[4..].Split('#');
            return parts.Length >= 3 ? string.Join('\\', parts.Take(3)) : null;
        }

        /// <summary>Key in <see cref="MatchToDocks"/>'s result for monitors behind a tunnel whose dock isn't known.</summary>
        public const string UnknownDock = "";

        /// <summary>
        /// Which monitors are plugged into a USB4 / Thunderbolt dock, by the dock's router instance id
        /// (<see cref="UnknownDock"/> when the dock can't be told).
        /// <para>Windows only sometimes says a monitor is on a DisplayPort tunnel (Intel's driver reports plain
        /// DisplayPort). The tunnels themselves come from the USB4 driver's trace (<paramref name="links"/>,
        /// administrator only): a USB4 controller built into the processor is fed by that processor's graphics,
        /// so the external DisplayPort monitors on those graphics are the tunneled ones, when their number
        /// matches the number of tunnels. Without the trace, only monitors Windows itself reports as tunneled are
        /// placed.</para>
        /// </summary>
        /// <param name="usb4HostIds">Instance ids of the computer's own USB4 host routers ("PCI\VEN_8086&amp;DEV_7EC2…").</param>
        public static Dictionary<string, List<DisplayMonitor>> MatchToDocks(
            IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<Usb4Link>? links, IEnumerable<string> usb4HostIds)
        {
            Dictionary<string, List<DisplayMonitor>> result = new(StringComparer.OrdinalIgnoreCase);
            if (links is null)
            {
                List<DisplayMonitor> known = monitors.Where(m => m.KnownTunneled).ToList();
                if (known.Count > 0)
                {
                    result[UnknownDock] = known;
                }
                return result;
            }

            List<Usb4Link> docks = links.Where(l => l.DisplayTunnels > 0).ToList();
            int tunnels = docks.Sum(l => l.DisplayTunnels);
            if (tunnels == 0)
            {
                return result;
            }

            // The integrated graphics of the processor the USB4 controller is part of: Intel for Intel, AMD for AMD.
            HashSet<uint> feeding = usb4HostIds
                .Select(id => VendorPattern().Match(id))
                .Where(m => m.Success)
                .Select(m => Convert.ToUInt32(m.Groups[1].Value, 16) switch { 0x1022 => 0x1002u, uint v => v })
                .ToHashSet();
            List<DisplayMonitor> candidates = monitors
                .Where(m => m.KnownTunneled || (m.MaybeTunneled && feeding.Contains(m.AdapterVendorId)))
                .ToList();
            if (candidates.Count != tunnels)
            {
                // Some other DisplayPort monitor on the same graphics (a motherboard port): can't tell which.
                candidates = candidates.Where(m => m.KnownTunneled).ToList();
                if (candidates.Count != tunnels)
                {
                    if (candidates.Count > 0)
                    {
                        result[UnknownDock] = candidates;
                    }
                    return result;
                }
            }

            result[docks.Count == 1 ? docks[0].InstanceId : UnknownDock] = candidates;
            return result;
        }

        [GeneratedRegex(@"VEN_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
        private static partial Regex VendorPattern();

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int QueryDisplayConfig(
            uint flags, ref uint numPathArrayElements, [Out] byte[] pathArray,
            ref uint numModeInfoArrayElements, [Out] byte[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DisplayConfigGetDeviceInfo([In, Out] byte[] requestPacket);
    }
}
