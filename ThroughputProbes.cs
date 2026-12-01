using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace TBT5Star
{
    public enum MeterKind
    {
        /// <summary>A disk: bytes read (to the PC) and written (to the device).</summary>
        Disk,

        /// <summary>A network adapter: bytes received (to the PC) and sent (to the device).</summary>
        Network,
    }

    /// <summary>Where a device's byte counters can be read.</summary>
    /// <param name="Key">Disk interface path, or network adapter GUID (NetCfgInstanceId).</param>
    /// <param name="Name">Name of the disk or adapter the counters belong to.</param>
    public sealed record MeterSource(MeterKind Kind, string Key, string Name);

    /// <summary>A drive's temperature and the limits the drive itself sets, in °C (limits null when it doesn't say).</summary>
    public readonly record struct DriveTemperature(double Celsius, double? WarningCelsius, double? CriticalCelsius);

    /// <summary>
    /// The thermal part of an NVMe drive's SMART / Health log: lifetime counters the drive keeps itself.
    /// "Light" and "heavy" are the NVMe thermal management levels 1 and 2 (TMT1 / TMT2).
    /// </summary>
    public readonly record struct NvmeThermalLog(
        bool TemperatureWarning,
        uint LightCount, uint LightSeconds,
        uint HeavyCount, uint HeavySeconds,
        uint MinutesAboveWarning, uint MinutesAboveCritical);

    /// <summary>A drive's thermal throttling: whether it is throttling now, and its lifetime totals.</summary>
    public sealed record DriveThrottle(
        bool Now,
        long LightCount, long LightSeconds,
        long HeavyCount, long HeavySeconds,
        long MinutesAboveWarning, long MinutesAboveCritical);

    /// <summary>Cumulative counters: bytes toward the PC, bytes toward the device, and I/O operations.</summary>
    public readonly record struct MeterReading(long BytesIn, long BytesOut, long Operations, double LinkBytesPerSecond);

    /// <summary>
    /// Reads per-device byte counters. Windows has no per-device counter for USB 3 / USB4 traffic in
    /// general, so these use the counters of the function that moves the bytes: the disk's own
    /// performance counters, and the network adapter's statistics. Neither needs admin rights.
    /// </summary>
    internal static class ThroughputProbes
    {
        private static readonly Guid DiskInterface = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");

        private const uint CmGetDeviceInterfaceListPresent = 0;
        private const uint CrSuccess = 0;
        private const uint IoctlDiskPerformance = 0x00070020;
        private const uint FileShareReadWrite = 0x1 | 0x2;
        private const uint OpenExisting = 3;
        private const int DiskPerformanceSize = 88;
        private const uint IoctlStorageQueryProperty = 0x002D1400;
        private const int StorageDeviceTemperatureProperty = 52;
        private const short NoTemperature = short.MinValue;
        private const int StorageDeviceProtocolSpecificProperty = 50;
        private const int ProtocolTypeNvme = 3;
        private const int NvmeDataTypeLogPage = 2;
        private const int NvmeLogSmartHealth = 0x02;
        private const int ProtocolSpecificDataSize = 40;   // STORAGE_PROTOCOL_SPECIFIC_DATA
        private const int SmartLogSize = 512;

        /// <summary>The disk interface paths (\\?\…) exposed by a disk device node.</summary>
        public static IReadOnlyList<string> DiskInterfaces(string deviceInstanceId)
        {
            Guid guid = DiskInterface;
            if (CM_Get_Device_Interface_List_SizeW(out uint length, in guid, deviceInstanceId, CmGetDeviceInterfaceListPresent) != CrSuccess
                || length <= 1)
            {
                return [];
            }

            char[] buffer = new char[length];
            if (CM_Get_Device_Interface_ListW(in guid, deviceInstanceId, buffer, length, CmGetDeviceInterfaceListPresent) != CrSuccess)
            {
                return [];
            }

            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>The adapter GUID that <see cref="NetworkInterface.Id"/> reports, read from the device's driver key.</summary>
        public static string? NetCfgInstanceId(string driverKey)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(driverKey))
            {
                return null;
            }

            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverKey);
                return key?.GetValue("NetCfgInstanceId") as string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        public static bool TryRead(MeterSource meter, IReadOnlyDictionary<string, NetworkInterface>? adapters, out MeterReading reading)
        {
            reading = default;
            return meter.Kind switch
            {
                MeterKind.Disk => TryReadDisk(meter.Key, out reading),
                MeterKind.Network => adapters is not null && TryReadNetwork(meter.Key, adapters, out reading),
                _ => false,
            };
        }

        private static bool TryReadDisk(string interfacePath, out MeterReading reading)
        {
            reading = default;

            // Open with no access rights (enough for this IOCTL, no admin needed) and close right
            // away: a handle held open would stop Windows from safely ejecting the drive.
            using SafeFileHandle handle = CreateFileW(interfacePath, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return false;
            }

            byte[] perf = new byte[DiskPerformanceSize];
            if (!DeviceIoControl(handle, IoctlDiskPerformance, IntPtr.Zero, 0, perf, (uint)perf.Length, out _, IntPtr.Zero))
            {
                return false;
            }

            // DISK_PERFORMANCE: BytesRead @0, BytesWritten @8, ReadCount @40, WriteCount @44.
            reading = new MeterReading(
                BitConverter.ToInt64(perf, 0),
                BitConverter.ToInt64(perf, 8),
                (long)BitConverter.ToUInt32(perf, 40) + BitConverter.ToUInt32(perf, 44),
                0);
            return true;
        }

        /// <summary>
        /// The drive's temperature, as Windows' storage stack reports it (IOCTL_STORAGE_QUERY_PROPERTY,
        /// StorageDeviceTemperatureProperty), through a handle with no access rights: no admin needed. Internal
        /// NVMe / SATA drives answer; a USB drive answers only when its enclosure's bridge chip passes it through.
        /// Null when the drive can't say (an error, no sensor, or 0 °C, which bridges report when they don't know).
        /// </summary>
        public static DriveTemperature? ReadTemperature(string interfacePath)
        {
            using SafeFileHandle handle = CreateFileW(interfacePath, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return null;
            }

            // STORAGE_PROPERTY_QUERY: PropertyId, QueryType = PropertyStandardQuery (0), AdditionalParameters.
            byte[] query = new byte[12];
            BitConverter.TryWriteBytes(query, StorageDeviceTemperatureProperty);
            byte[] data = new byte[512];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, query, (uint)query.Length, data, (uint)data.Length, out uint got, IntPtr.Zero)
                || got < 40)
            {
                return null;
            }

            // STORAGE_TEMPERATURE_DATA_DESCRIPTOR: CriticalTemperature @8, WarningTemperature @10, InfoCount @12,
            // then 16-byte STORAGE_TEMPERATURE_INFO entries from @24, each with its Temperature @2. Entry 0 is the
            // drive's overall ("composite") temperature.
            short critical = BitConverter.ToInt16(data, 8);
            short warning = BitConverter.ToInt16(data, 10);
            ushort count = BitConverter.ToUInt16(data, 12);
            short celsius = BitConverter.ToInt16(data, 26);
            if (count == 0 || celsius is NoTemperature or <= 0 or > 150)
            {
                return null;
            }

            return new DriveTemperature(
                celsius,
                warning is NoTemperature or <= 0 ? null : warning,
                critical is NoTemperature or <= 0 ? null : critical);
        }

        /// <summary>
        /// The thermal counters of an NVMe drive's SMART / Health log (log page 02h), asked through Windows' NVMe
        /// driver (IOCTL_STORAGE_QUERY_PROPERTY, StorageDeviceProtocolSpecificProperty) with a handle with no
        /// access rights: no admin needed. Answered by NVMe drives Windows talks to directly, which includes SSDs
        /// in USB4 / Thunderbolt enclosures (PCIe tunnel); not by drives behind a USB bridge chip. Null then.
        /// </summary>
        public static NvmeThermalLog? ReadNvmeThermalLog(string interfacePath)
        {
            using SafeFileHandle handle = CreateFileW(interfacePath, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return null;
            }

            // STORAGE_PROPERTY_QUERY (PropertyId, QueryType) followed by STORAGE_PROTOCOL_SPECIFIC_DATA and room for the log.
            byte[] query = new byte[8 + ProtocolSpecificDataSize + SmartLogSize];
            BitConverter.TryWriteBytes(query.AsSpan(0), StorageDeviceProtocolSpecificProperty);
            BitConverter.TryWriteBytes(query.AsSpan(8), ProtocolTypeNvme);
            BitConverter.TryWriteBytes(query.AsSpan(12), NvmeDataTypeLogPage);
            BitConverter.TryWriteBytes(query.AsSpan(16), NvmeLogSmartHealth);        // ProtocolDataRequestValue
            BitConverter.TryWriteBytes(query.AsSpan(24), ProtocolSpecificDataSize);  // ProtocolDataOffset
            BitConverter.TryWriteBytes(query.AsSpan(28), SmartLogSize);              // ProtocolDataLength

            byte[] reply = new byte[query.Length];
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, query, (uint)query.Length, reply, (uint)reply.Length, out uint got, IntPtr.Zero))
            {
                return null;
            }

            // STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version, Size, then the STORAGE_PROTOCOL_SPECIFIC_DATA (@8) whose
            // ProtocolDataOffset (@8+16) says where the log starts, counted from that structure.
            int log = 8 + BitConverter.ToInt32(reply, 8 + 16);
            if (log < 8 || log + SmartLogSize > got)
            {
                return null;
            }

            // SMART / Health log: Critical Warning @0 (bit 1 = temperature), Warning / Critical Composite Temperature
            // Time @200 / @204 (minutes), Thermal Management Temperature 1 / 2 Transition Count @216 / @220,
            // Total Time For Thermal Management Temperature 1 / 2 @224 / @228 (seconds).
            return new NvmeThermalLog(
                (reply[log] & 0x02) != 0,
                BitConverter.ToUInt32(reply, log + 216), BitConverter.ToUInt32(reply, log + 224),
                BitConverter.ToUInt32(reply, log + 220), BitConverter.ToUInt32(reply, log + 228),
                BitConverter.ToUInt32(reply, log + 200), BitConverter.ToUInt32(reply, log + 204));
        }

        private static bool TryReadNetwork(string adapterId, IReadOnlyDictionary<string, NetworkInterface> adapters, out MeterReading reading)
        {
            reading = default;
            if (!adapters.TryGetValue(adapterId, out NetworkInterface? nic))
            {
                return false;
            }

            try
            {
                IPInterfaceStatistics stats = nic.GetIPStatistics();
                long speed = nic.OperationalStatus == OperationalStatus.Up ? Math.Max(0, nic.Speed) : 0;
                reading = new MeterReading(
                    stats.BytesReceived,
                    stats.BytesSent,
                    stats.UnicastPacketsReceived + stats.UnicastPacketsSent,
                    speed / 8.0);
                return true;
            }
            catch (NetworkInformationException)
            {
                return false;
            }
        }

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
            SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inBufferSize,
            [Out] byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle device, uint ioControlCode, byte[] inBuffer, uint inBufferSize,
            [Out] byte[] outBuffer, uint outBufferSize, out uint bytesReturned, IntPtr overlapped);
    }
}
