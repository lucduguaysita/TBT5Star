using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace TBT5Star
{
    /// <summary>One thing that happened to a device.</summary>
    /// <param name="Severity">"info", "warning" or "error".</param>
    /// <param name="Device">The device it concerns, as the pages name it; null when it can't be told.</param>
    /// <param name="DeviceId">That device's instance id, the same id the Throughput and Topology pages use.</param>
    /// <param name="PathIds">The device's id and the ids of the docks / hubs / controllers in front of it.</param>
    /// <param name="Source">Where it came from: the device watcher, or the Windows log provider and event id.</param>
    public sealed record DeviceLogEntry(
        long Id,
        DateTimeOffset Time,
        string Severity,
        string Title,
        string? Device,
        string? DeviceId,
        IReadOnlyList<string> PathIds,
        string? Path,
        string Detail,
        string Source);

    /// <summary>
    /// What happened to the USB / USB4 devices: arrivals, removals and devices that fail to start (watched live),
    /// and storage resets, retried I/O and other storage / USB warnings from the Windows System log (the last
    /// week at startup, then live). Log events name an adapter ("\Device\RaidPort1") or a disk ("\Device\Harddisk2");
    /// those are matched to the drives on screen. Reading the System log needs no admin rights.
    /// </summary>
    public sealed partial class DeviceLog(TBT5StarCollector collector, DeviceWatcher watcher, LiveEvents live, ILogger<DeviceLog> logger)
        : BackgroundService
    {
        private const int Capacity = 2000;
        private static readonly TimeSpan History = TimeSpan.FromDays(7);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        // Storage and USB drivers that report problems in the System log. Informational events are left out.
        private static readonly string[] Providers =
        [
            "stornvme", "storahci", "storport", "Microsoft-Windows-StorPort", "disk", "partmgr", "volmgr",
            "Ntfs", "Microsoft-Windows-Ntfs", "UASPStor", "USBSTOR", "USBHUB3", "USBXHCI", "usbhub",
        ];

        private readonly object _gate = new();
        private readonly List<DeviceLogEntry> _entries = [];
        private long _nextId;
        private Snapshot _snapshot = Snapshot.Empty;

        public IReadOnlyList<DeviceLogEntry> Entries()
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield(); // don't hold up the app's start
            try
            {
                _snapshot = Snapshot.Take(collector.Collect());
                LoadHistory();
                foreach (Known device in _snapshot.Devices.Values.Where(d => d.Problem != 0))
                {
                    Add("error", "Not working", device, $"{DeviceProblems.Describe(device.Problem)} (already when TBT5Star started).",
                        "Device watcher", DateTimeOffset.Now);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Reading the device history failed");
            }

            watcher.ReportChanged += OnReportChanged;
            using EventLogWatcher? logWatcher = WatchSystemLog();
            try
            {
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // shutting down
            }
            finally
            {
                watcher.ReportChanged -= OnReportChanged;
                if (logWatcher is not null)
                {
                    logWatcher.Enabled = false;
                }
            }
        }

#if DEBUG
        /// <summary>Debug builds only: log a made-up storage reset on the first device shown, to try the pages.</summary>
        public void Simulate()
        {
            Known? device = _snapshot.Devices.Values.FirstOrDefault(d => d.PathIds.Count > 1);
            Add("warning", "Storage reset: the drive stopped answering", device,
                @"Reset to device, \Device\RaidPort9, was issued. (simulated)", "Debug simulation · stornvme 129", DateTimeOffset.Now);
        }
#endif

        // ---------- the device watcher: arrivals, removals, devices that stop or start working ----------

        private void OnReportChanged(UsbReport report)
        {
            try
            {
                Snapshot before = _snapshot;
                Snapshot after = Snapshot.Take(report);
                _snapshot = after;
                DateTimeOffset now = DateTimeOffset.Now;

                foreach (Known device in after.Devices.Values.Where(d => !before.Devices.ContainsKey(d.Id)))
                {
                    if (device.Problem != 0)
                    {
                        Add("error", "Not working", device, DeviceProblems.Describe(device.Problem), "Device watcher", now);
                    }
                    else
                    {
                        Add("info", "Connected", device, device.Kind, "Device watcher", now);
                    }
                }

                foreach (Known device in before.Devices.Values.Where(d => !after.Devices.ContainsKey(d.Id)))
                {
                    Add("info", "Disconnected", device, device.Kind, "Device watcher", now);
                }

                foreach (Known device in after.Devices.Values)
                {
                    if (before.Devices.TryGetValue(device.Id, out Known? old) && old.Problem != device.Problem)
                    {
                        if (device.Problem != 0)
                        {
                            Add("error", "Stopped working", device, DeviceProblems.Describe(device.Problem), "Device watcher", now);
                        }
                        else
                        {
                            Add("info", "Working again", device, device.Kind, "Device watcher", now);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Recording a device change failed");
            }
        }

        // ---------- the Windows System log ----------

        private static string Query(TimeSpan? within)
        {
            string providers = string.Join(" or ", Providers.Select(p => $"@Name='{p}'"));
            string time = within is { } w ? $" and TimeCreated[timediff(@SystemTime) <= {(long)w.TotalMilliseconds}]" : string.Empty;
            return $"*[System[Provider[{providers}] and (Level=1 or Level=2 or Level=3){time}]]";
        }

        private void LoadHistory()
        {
            try
            {
                using EventLogReader reader = new(new EventLogQuery("System", PathType.LogName, Query(History)));
                while (reader.ReadEvent() is { } record)
                {
                    using (record)
                    {
                        AddLogRecord(record);
                    }
                }
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Reading the Windows System log failed");
            }
        }

        private EventLogWatcher? WatchSystemLog()
        {
            try
            {
                EventLogWatcher logWatcher = new(new EventLogQuery("System", PathType.LogName, Query(null)));
                logWatcher.EventRecordWritten += (_, e) =>
                {
                    if (e.EventRecord is { } record)
                    {
                        using (record)
                        {
                            AddLogRecord(record);
                        }
                    }
                };
                logWatcher.Enabled = true;
                return logWatcher;
            }
            catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Watching the Windows System log failed; storage resets won't show live");
                return null;
            }
        }

        private void AddLogRecord(EventRecord record)
        {
            try
            {
                string provider = record.ProviderName ?? "?";
                int id = record.Id;
                string[] values = record.Properties.Select(p => p.Value?.ToString() ?? string.Empty).ToArray();
                string message = Describe(record, values);
                Known? device = FindDevice(values, message);
                (string title, string? severity) = TitleFor(provider, id);
                severity ??= record.Level is 1 or 2 ? "error" : "warning";
                DateTimeOffset time = record.TimeCreated is { } t ? new DateTimeOffset(t) : DateTimeOffset.Now;
                Add(severity, title, device, message, $"Windows System log · {provider} {id}", time);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not read an event log record");
            }
        }

        private static string Describe(EventRecord record, string[] values)
        {
            string? text = null;
            try
            {
                text = record.FormatDescription();
            }
            catch (EventLogException)
            {
                // no message resources for this provider
            }

            text = string.IsNullOrWhiteSpace(text) ? string.Join(" · ", values.Where(v => v.Length > 0)) : text;
            return Whitespace().Replace(text, " ").Trim();
        }

        // Known events get a plain-words title; the rest are named after their driver.
        private static (string Title, string? Severity) TitleFor(string provider, int id) => (provider.ToLowerInvariant(), id) switch
        {
            (_, 129) => ("Storage reset: the drive stopped answering", "warning"),
            ("disk", 153) => ("I/O retried", "warning"),
            ("disk", 157) => ("Disk surprise-removed", "error"),
            ("disk", 158) => ("Duplicate disk identifier", "warning"),
            ("disk", 7) => ("Bad block", "error"),
            ("disk", 11) => ("Controller error", "error"),
            ("disk", 51) => ("Paging I/O error", "error"),
            ("disk", 52) => ("Drive predicts its own failure", "error"),
            (_, 11) => ("Controller error", null),
            ("ntfs" or "microsoft-windows-ntfs", _) => ("File system problem", null),
            ("volmgr", _) => ("Volume manager", null),
            ("partmgr", _) => ("Partition manager", null),
            ("usbhub3" or "usbhub" or "usbxhci", _) => ("USB problem", null),
            _ => ($"{provider} event {id}", null),
        };

        private Known? FindDevice(string[] values, string message)
        {
            Snapshot snapshot = _snapshot;
            foreach (string text in values.Append(message))
            {
                if (RaidPort().Match(text) is { Success: true } port
                    && snapshot.ByAdapter.TryGetValue($@"\Device\RaidPort{port.Groups[1].Value}", out Known? byPort))
                {
                    return byPort;
                }

                if (HarddiskNumber().Match(text) is { Success: true } disk
                    && snapshot.ByDiskNumber.TryGetValue(int.Parse(disk.Groups["n"].Value), out Known? byDisk))
                {
                    return byDisk;
                }
            }

            return null;
        }

        private void Add(string severity, string title, Known? device, string detail, string source, DateTimeOffset time)
        {
            DeviceLogEntry entry;
            lock (_gate)
            {
                entry = new DeviceLogEntry(
                    ++_nextId, time, severity, title, device?.Label, device?.Id, device?.PathIds ?? [], device?.Path, detail, source);

                // Kept in time order: history arrives oldest first, live events are newer than everything else.
                int at = _entries.Count;
                while (at > 0 && _entries[at - 1].Time > time)
                {
                    at--;
                }

                _entries.Insert(at, entry);
                if (_entries.Count > Capacity)
                {
                    _entries.RemoveAt(0);
                }
            }

            live.Publish("log", JsonSerializer.Serialize(entry, Json));
        }

        [GeneratedRegex(@"\\Device\\RaidPort(\d+)", RegexOptions.IgnoreCase)]
        private static partial Regex RaidPort();

        [GeneratedRegex(@"\\Device\\Harddisk(?<n>\d+)|\bDisk (?<n>\d+)\b", RegexOptions.IgnoreCase)]
        private static partial Regex HarddiskNumber();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        // ---------- what is connected, and which disk / storage adapter belongs to which device ----------

        private sealed record Known(string Id, string Label, string Kind, string? Path, IReadOnlyList<string> PathIds, int Problem);

        private sealed record Snapshot(
            Dictionary<string, Known> Devices,
            Dictionary<int, Known> ByDiskNumber,
            Dictionary<string, Known> ByAdapter)
        {
            public static readonly Snapshot Empty = new([], [], []);

            public static Snapshot Take(UsbReport report)
            {
                Dictionary<string, Known> devices = new(StringComparer.OrdinalIgnoreCase);
                Dictionary<int, Known> byDisk = [];
                Dictionary<string, Known> byAdapter = new(StringComparer.OrdinalIgnoreCase);
                if (report.Error is not null)
                {
                    return new(devices, byDisk, byAdapter);
                }

                TopologyNode root = UsbTopology.Build(report, Environment.MachineName);
                foreach ((TopologyNode node, IReadOnlyList<TopologyNode> path) in UsbTopology.Descendants(root))
                {
                    Known known = new(
                        node.Id,
                        node.Label,
                        node.Detail.Split('\n')[0],
                        path.Count > 0 ? string.Join(" › ", path.Select(p => p.Label)) : null,
                        [node.Id, .. path.Select(p => p.Id)],
                        node.Problem);
                    devices[node.Id] = known;

                    foreach (MeterSource disk in node.Meters.Where(m => m.Kind == MeterKind.Disk))
                    {
                        if (StorageAddress.Of(disk.Key) is { } address)
                        {
                            byDisk.TryAdd(address.DiskNumber, known);
                            if (address.Adapter is { } adapter)
                            {
                                byAdapter.TryAdd(adapter, known);
                            }
                        }
                    }
                }

                return new(devices, byDisk, byAdapter);
            }
        }

        /// <summary>A disk's number (\Device\HarddiskN) and its storage adapter (\Device\RaidPortN), asked with no access rights.</summary>
        private sealed record StorageAddress(int DiskNumber, string? Adapter)
        {
            public static StorageAddress? Of(string diskInterface)
            {
                using SafeFileHandle handle = CreateFileW(diskInterface, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    return null;
                }

                // STORAGE_DEVICE_NUMBER: DeviceType, DeviceNumber, PartitionNumber.
                byte[] number = new byte[12];
                if (!DeviceIoControl(handle, IoctlStorageGetDeviceNumber, IntPtr.Zero, 0, number, number.Length, out _, IntPtr.Zero))
                {
                    return null;
                }

                // SCSI_ADDRESS: Length, PortNumber, PathId, TargetId, Lun. Port N is the DOS name "ScsiN:",
                // which links to the adapter's own name, the one storage drivers log ("\Device\RaidPort1").
                string? adapter = null;
                byte[] address = new byte[8];
                if (DeviceIoControl(handle, IoctlScsiGetAddress, IntPtr.Zero, 0, address, address.Length, out _, IntPtr.Zero))
                {
                    StringBuilder target = new(260);
                    if (QueryDosDeviceW($"Scsi{address[4]}:", target, (uint)target.Capacity) > 0)
                    {
                        adapter = target.ToString();
                    }
                }

                return new StorageAddress(BitConverter.ToInt32(number, 4), adapter);
            }

            private const uint IoctlStorageGetDeviceNumber = 0x002D1080;
            private const uint IoctlScsiGetAddress = 0x00041018;

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            private static extern SafeFileHandle CreateFileW(
                string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
                uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

            [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool DeviceIoControl(
                SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, int inBufferSize,
                [Out] byte[] outBuffer, int outBufferSize, out int bytesReturned, IntPtr overlapped);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            private static extern uint QueryDosDeviceW(string deviceName, StringBuilder targetPath, uint max);
        }
    }

    /// <summary>Windows' device problem codes (the "Code 43" of Device Manager), in plain words.</summary>
    public static class DeviceProblems
    {
        public static string Describe(int code) => code switch
        {
            1 => "Not configured correctly (code 1)",
            3 => "Driver may be corrupted or the system is low on memory (code 3)",
            10 => "Device cannot start (code 10)",
            12 => "Not enough free resources (code 12)",
            14 => "Needs a restart (code 14)",
            18 => "Drivers need reinstalling (code 18)",
            19 => "Configuration in the registry is damaged (code 19)",
            21 => "Being removed (code 21)",
            22 => "Disabled (code 22)",
            24 => "Not present or not working properly (code 24)",
            28 => "No driver installed (code 28)",
            29 => "Disabled by the firmware (code 29)",
            31 => "Driver could not be loaded (code 31)",
            39 => "Driver is corrupted or missing (code 39)",
            43 => "Stopped after reporting problems: not recognized (code 43)",
            45 => "Not connected (code 45)",
            47 => "Prepared for safe removal (code 47)",
            48 => "Driver blocked (code 48)",
            52 => "Driver signature could not be verified (code 52)",
            _ => $"Problem code {code}",
        };
    }
}
