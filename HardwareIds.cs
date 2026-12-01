using System.Reflection;
using System.Text.RegularExpressions;

namespace TBT5Star
{
    /// <summary>
    /// Names from the public ID databases (usb.ids from linux-usb.org, pci.ids from pci-ids.ucw.cz), embedded in
    /// the exe. Used only where Windows gives a device a name that says nothing about it ("Generic USB Hub",
    /// "PCI Express Upstream Switch Port"): the database tells which chip or product it is.
    /// </summary>
    internal static partial class HardwareIds
    {
        private static readonly Lazy<IdTable> Usb = new(() => IdTable.Load("usb.ids"));
        private static readonly Lazy<IdTable> Pci = new(() => IdTable.Load("pci.ids"));

        /// <summary>
        /// <paramref name="windowsName"/> when it already says what the device is; otherwise the database's
        /// "Vendor Product", or the Windows name with the vendor added when only the vendor is listed.
        /// </summary>
        public static string Describe(string instanceId, string windowsName)
        {
            if (windowsName.Length > 0 && !NonDescriptive().IsMatch(windowsName))
            {
                return windowsName;
            }

            Match m = VendorAndDevice().Match(instanceId);
            if (!m.Success)
            {
                return windowsName;
            }

            IdTable table = m.Groups["kind"].Value.Equals("VEN", StringComparison.OrdinalIgnoreCase) ? Pci.Value : Usb.Value;
            ushort vendorId = Convert.ToUInt16(m.Groups["vendor"].Value, 16);
            ushort deviceId = Convert.ToUInt16(m.Groups["device"].Value, 16);
            if (!table.Vendors.TryGetValue(vendorId, out string? vendor))
            {
                return windowsName;
            }

            vendor = ShortVendor(vendor);
            if (table.Devices.TryGetValue(((uint)vendorId << 16) | deviceId, out string? product))
            {
                return product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : $"{vendor} {product}";
            }

            return windowsName.Length > 0 ? $"{windowsName} ({vendor})" : vendor;
        }

        // "Intel Corporation" -> "Intel", "VMware, Inc." -> "VMware", "Advanced Micro Devices, Inc. [AMD]" -> "AMD".
        private static string ShortVendor(string vendor)
        {
            Match bracket = BracketedShortName().Match(vendor);
            if (bracket.Success)
            {
                return bracket.Groups[1].Value.Trim();
            }

            string shorter = vendor;
            while (true)
            {
                string next = CompanySuffix().Replace(shorter, string.Empty).TrimEnd(' ', ',');
                if (next == shorter || next.Length == 0)
                {
                    return shorter;
                }

                shorter = next;
            }
        }

        // Names Windows gives from the driver or the device's class, not from the device itself.
        [GeneratedRegex("""
            ^\s*(
                (generic|standard)\b.*
              | (usb\s*)?(wireless\s+)?(receiver|nano\s+receiver|input\s+device|composite\s+device|device|mass\s+storage\s+device)
              | usb\s+attached\s+scsi\b.*
              | (usb\s*[\d.]*\s*)?(super\s*speed\s*(plus\s*)?)?(usb\s*[\d.]*\s*)?hub(\s*\[mtt\])?
              | universal\s+serial\s+bus\s+\(usb\)\s+controller
              | usb\s+(xhci|ehci|ohci|uhci)\s+compliant\s+host\s+controller
              | .*\bhost\s+controller\b.*\(microsoft\)
              | pci(\s*express)?\s*(-\s*to\s*-|\s+to\s+)\s*pci\s+bridge
              | pci\s+express\s+(upstream|downstream)\s+switch\s+port
              | pci\s+express\s+root\s+port
              | pci\s+device
              | usb4(\(tm\))?\s+(host|device|root\s+device)\s+router(\s*\(microsoft\))?
            )\s*$
            """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant)]
        private static partial Regex NonDescriptive();

        // "USB\VID_0E0F&PID_0002\…", "USB4\VID_8087&PID_…", "PCI\VEN_8086&DEV_5782&…"
        [GeneratedRegex(@"\b(?<kind>VID|VEN)_(?<vendor>[0-9A-F]{4})&(?:PID|DEV)_(?<device>[0-9A-F]{4})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex VendorAndDevice();

        [GeneratedRegex(@"\[([^\]]+)\]\s*$")]
        private static partial Regex BracketedShortName();

        [GeneratedRegex(@",?\s+(inc|incorporated|corp|corporation|co|company|ltd|limited|llc|gmbh|ag|s\.?a|technology|technologies|semiconductor)\.?,?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex CompanySuffix();

        private sealed class IdTable
        {
            public Dictionary<ushort, string> Vendors { get; } = [];

            /// <summary>Keyed by vendor &lt;&lt; 16 | device.</summary>
            public Dictionary<uint, string> Devices { get; } = [];

            // The format: "vvvv  Vendor name" at the start of a line, "\tdddd  Device name" under it, deeper
            // levels with two tabs (ignored). Class lists and other sections follow the vendors: any other
            // line at the start of a line ends the current vendor.
            public static IdTable Load(string resource)
            {
                IdTable table = new();
                using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource);
                if (stream is null)
                {
                    return table;
                }

                using StreamReader reader = new(stream);
                ushort? vendor = null;
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    if (line[0] != '\t')
                    {
                        vendor = TryEntry(line, 0, out ushort id, out string name) ? id : null;
                        if (vendor is not null)
                        {
                            table.Vendors.TryAdd(id, name);
                        }
                    }
                    else if (vendor is { } v && line.Length > 1 && line[1] != '\t' && TryEntry(line, 1, out ushort device, out string deviceName))
                    {
                        table.Devices.TryAdd(((uint)v << 16) | device, deviceName);
                    }
                }

                return table;
            }

            private static bool TryEntry(string line, int start, out ushort id, out string name)
            {
                id = 0;
                name = string.Empty;
                if (line.Length < start + 7 || line[start + 4] != ' ' || line[start + 5] != ' '
                    || !ushort.TryParse(line.AsSpan(start, 4), System.Globalization.NumberStyles.HexNumber, null, out id))
                {
                    return false;
                }

                name = line[(start + 6)..].Trim();
                return name.Length > 0;
            }
        }
    }
}
