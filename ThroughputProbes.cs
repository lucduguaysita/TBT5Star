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
    }
}
