using System.Diagnostics;
using System.Net.NetworkInformation;

namespace TBT5Star
{
    /// <summary>One device, or one dock / hub / controller summing the devices behind it.</summary>
    /// <param name="Kind">"disk", "network", "mixed", or "group" for a dock / hub / controller.</param>
    /// <param name="In">Bytes/s toward the PC (read / received), one value per entry of <see cref="ThroughputSnapshot.Times"/>; null when unplugged.</param>
    /// <param name="Out">Bytes/s toward the device (written / sent).</param>
    /// <param name="TotalIn">Bytes toward the PC since monitoring started.</param>
    /// <param name="LinkBytesPerSecond">Theoretical maximum of the link, per direction: the network link speed for an
    /// adapter, the negotiated USB / PCIe / USB4 link for anything else. Null when unknown.</param>
    /// <param name="LinkLabel">What that link is: "USB 3.2 Gen 2 (10 Gbit/s)", "PCIe 4.0 ×4", "Network link (1 Gbit/s)".</param>
    /// <param name="Operations">Current I/O operations per second (disks) or packets per second (network).</param>
    /// <param name="Ops">Disk I/O operations per second (IOPS), aligned with <see cref="In"/>; null entries where
    /// unknown, and all null for a network adapter.</param>
    public sealed record ThroughputSeries(
        string Id,
        string Label,
        string Icon,
        int Gen,
        string Kind,
        string Path,
        bool Present,
        int DeviceCount,
        IReadOnlyList<double?> In,
        IReadOnlyList<double?> Out,
        long TotalIn,
        long TotalOut,
        double? LinkBytesPerSecond,
        string? LinkLabel,
        double? Operations,
        double? TemperatureCelsius = null,
        double? WarningCelsius = null,
        double? CriticalCelsius = null,
        DriveThrottle? Throttle = null,
        IReadOnlyList<double?>? Ops = null);

    public sealed record UnmeasuredDevice(string Label, string Icon);

    /// <param name="Times">Sample times (Unix ms), oldest first.</param>
    public sealed record ThroughputSnapshot(
        string? Error,
        int IntervalMs,
        long StartedAt,
        IReadOnlyList<long> Times,
        IReadOnlyList<ThroughputSeries> Devices,
        IReadOnlyList<ThroughputSeries> Groups,
        IReadOnlyList<UnmeasuredDevice> Unmeasured);

    /// <summary>
    /// Samples the byte counters of every measurable USB / USB4 device once a second and keeps
    /// the last five minutes. It only runs while someone is looking (a request in the last 30 s),
    /// and re-reads the device tree every few seconds to follow plugs and unplugs.
    /// </summary>
    public sealed class ThroughputMonitor(TBT5StarCollector collector, DeviceWatcher watcher, ILogger<ThroughputMonitor> logger) : BackgroundService
    {
        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
        private const int Capacity = 300;                       // 5 minutes at 1 sample/s
        private static readonly TimeSpan RescanEvery = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan IdleAfter = TimeSpan.FromSeconds(30);

        private static readonly HashSet<DeviceCategory> Infrastructure =
            [DeviceCategory.Computer, DeviceCategory.Controller, DeviceCategory.Hub, DeviceCategory.Dock];

        private readonly object _gate = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<long> _times = [];
        private readonly Dictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MeterReading> _last = new(StringComparer.OrdinalIgnoreCase);

        // Drive temperatures change slowly, and reading one asks the drive itself: every few seconds is plenty.
        private static readonly TimeSpan TemperatureEvery = TimeSpan.FromSeconds(5);
        private readonly Dictionary<string, (DriveTemperature? Value, TimeSpan ReadAt)> _temperatures = new(StringComparer.OrdinalIgnoreCase);

        // NVMe thermal counters per disk, read with the temperature: the previous reading, and when they last went up.
        // A drive is "throttling now" while its counters keep going up, and for a little while after.
        private static readonly TimeSpan ThrottleHold = TimeSpan.FromSeconds(15);
        private readonly Dictionary<string, (NvmeThermalLog? Log, TimeSpan ReadAt, TimeSpan? RoseAt)> _thermal = new(StringComparer.OrdinalIgnoreCase);

        private List<(TopologyNode Node, IReadOnlyList<TopologyNode> Path)> _metered = [];
        private List<UnmeasuredDevice> _unmeasured = [];
        private string? _error;
        private long _startedAt;
        private TimeSpan _lastSample;
        private TimeSpan? _lastScan;
        private volatile bool _rescanRequested;
        private long _lastRequestTicks = -(long)IdleAfter.TotalMilliseconds; // nobody has asked yet: idle from the start

        private bool IsWatched => Environment.TickCount64 - Interlocked.Read(ref _lastRequestTicks) < IdleAfter.TotalMilliseconds;

        public ThroughputSnapshot Snapshot()
        {
            Interlocked.Exchange(ref _lastRequestTicks, Environment.TickCount64);

            lock (_gate)
            {
                List<ThroughputSeries> devices = _tracks.Values
                    .OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(t => t.Label, StringComparer.OrdinalIgnoreCase)
                    .Select(t => t.ToSeries())
                    .ToList();

                return new ThroughputSnapshot(
                    _error,
                    (int)Interval.TotalMilliseconds,
                    _startedAt,
                    [.. _times],
                    devices,
                    BuildGroups(),
                    [.. _unmeasured]);
            }
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // A device came or went: pick it up on the next sample rather than at the next periodic rescan.
            Action rescanSoon = () => _rescanRequested = true;
            watcher.Changed += rescanSoon;
            using var unsubscribe = stoppingToken.Register(() => watcher.Changed -= rescanSoon);

            using PeriodicTimer timer = new(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!IsWatched)
                {
                    Reset();
                    continue;
                }

                try
                {
                    if (_rescanRequested || _lastScan is not { } scanned || _clock.Elapsed - scanned >= RescanEvery)
                    {
                        _rescanRequested = false;
                        Rescan();
                    }

                    Sample();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Throughput sampling failed");
                }
            }
        }

        private void Reset()
        {
            lock (_gate)
            {
                if (_times.Count == 0 && _tracks.Count == 0)
                {
                    return;
                }

                _times.Clear();
                _tracks.Clear();
                _last.Clear();
                _temperatures.Clear();
                _thermal.Clear();
                _metered = [];
                _unmeasured = [];
                _lastScan = null;
            }
        }

        private void Rescan()
        {
            // Reading the device tree takes a few tens of ms: do it outside the lock.
            UsbReport report = collector.Collect();
            _lastScan = _clock.Elapsed;

            List<(TopologyNode, IReadOnlyList<TopologyNode>)> metered = [];
            List<UnmeasuredDevice> unmeasured = [];
            if (report.Error is null)
            {
                TopologyNode host = UsbTopology.Build(report, Environment.MachineName);
                HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);
                foreach ((TopologyNode node, IReadOnlyList<TopologyNode> path) in UsbTopology.Descendants(host))
                {
                    if (node.Meters.Count > 0)
                    {
                        // One series per device: a second entry with the same id would add two samples a
                        // second to one history, the second always 0 (its counters were just read).
                        if (seenIds.Add(node.Id))
                        {
                            metered.Add((node, path));
                        }
                    }
                    else if (!Infrastructure.Contains(node.Category))
                    {
                        unmeasured.Add(new UnmeasuredDevice(node.Label, node.Icon));
                    }
                }
            }

            lock (_gate)
            {
                _error = report.Error;
                _metered = metered;
                _unmeasured = unmeasured;
            }
        }

        private void Sample()
        {
            // Network statistics come from one call for all adapters; skip it when no adapter is watched.
            Dictionary<string, NetworkInterface>? adapters = null;
            if (_metered.Any(m => m.Node.Meters.Any(x => x.Kind == MeterKind.Network)))
            {
                adapters = new(StringComparer.OrdinalIgnoreCase);
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    adapters.TryAdd(nic.Id, nic);
                }
            }

            // Read every counter before taking the lock: a drive that stalls must not block Snapshot().
            TimeSpan now = _clock.Elapsed;
            Dictionary<string, Probe> probes = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> attempted = new(StringComparer.OrdinalIgnoreCase);
            foreach ((TopologyNode node, _) in _metered)
            {
                foreach (MeterSource meter in node.Meters)
                {
                    if (!attempted.Add(meter.Key) || !ThroughputProbes.TryRead(meter, adapters, out MeterReading reading))
                    {
                        continue;
                    }

                    bool disk = meter.Kind == MeterKind.Disk;
                    probes[meter.Key] = new Probe(
                        reading,
                        disk ? TemperatureOf(meter.Key, now) : null,
                        disk ? ThrottleOf(meter.Key, now) : null);
                }
            }

            lock (_gate)
            {
                double seconds = (now - _lastSample).TotalSeconds;
                _lastSample = now;

                if (_times.Count == 0)
                {
                    _startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                }

                _times.Add(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                HashSet<Track> sampled = [];
                HashSet<string> readKeys = new(StringComparer.OrdinalIgnoreCase);

                foreach ((TopologyNode node, IReadOnlyList<TopologyNode> path) in _metered)
                {
                    Track track = TrackFor(node, path);
                    if (sampled.Contains(track))
                    {
                        continue; // exactly one value per series per sample, so it stays aligned with _times
                    }

                    double inRate = 0, outRate = 0, opsRate = 0, diskOpsRate = 0, link = 0;
                    bool hasRate = false, hasDiskOps = false, readable = false;
                    DriveTemperature? hottest = null;
                    DriveThrottle? throttle = null;

                    foreach (MeterSource meter in node.Meters)
                    {
                        // A counter is read once per sample: listed twice, it would read 0 the second time.
                        if (!readKeys.Add(meter.Key))
                        {
                            continue;
                        }

                        if (!probes.TryGetValue(meter.Key, out Probe probe))
                        {
                            continue;
                        }

                        MeterReading reading = probe.Reading;
                        readable = true;
                        link += reading.LinkBytesPerSecond;

                        // The first reading only sets the baseline; counters that went backwards were reset.
                        if (_last.TryGetValue(meter.Key, out MeterReading previous) && seconds > 0)
                        {
                            long dIn = Math.Max(0, reading.BytesIn - previous.BytesIn);
                            long dOut = Math.Max(0, reading.BytesOut - previous.BytesOut);
                            long dOps = Math.Max(0, reading.Operations - previous.Operations);
                            inRate += dIn / seconds;
                            outRate += dOut / seconds;
                            opsRate += dOps / seconds;
                            if (meter.Kind == MeterKind.Disk)
                            {
                                diskOpsRate += dOps / seconds; // IOPS: disks only, not network packets
                                hasDiskOps = true;
                            }
                            track.TotalIn += dIn;
                            track.TotalOut += dOut;
                            hasRate = true;
                        }

                        _last[meter.Key] = reading;

                        if (probe.Temperature is { } t && (hottest is null || t.Celsius > hottest.Value.Celsius))
                        {
                            hottest = t;
                        }

                        if (probe.Throttle is { } th)
                        {
                            throttle = throttle is null ? th : new DriveThrottle(
                                throttle.Now || th.Now,
                                throttle.LightCount + th.LightCount, throttle.LightSeconds + th.LightSeconds,
                                throttle.HeavyCount + th.HeavyCount, throttle.HeavySeconds + th.HeavySeconds,
                                Math.Max(throttle.MinutesAboveWarning, th.MinutesAboveWarning),
                                Math.Max(throttle.MinutesAboveCritical, th.MinutesAboveCritical));
                        }
                    }

                    if (!readable)
                    {
                        continue;
                    }

                    track.Present = true;
                    if (link > 0)
                    {
                        // A network adapter can't beat its network link, whatever bus it sits on.
                        track.LinkBytesPerSecond = link;
                        track.LinkLabel = $"Network link ({FormatBits(link * 8)})";
                    }
                    else
                    {
                        track.LinkBytesPerSecond = node.Link?.BytesPerSecond;
                        track.LinkLabel = node.Link?.Label;
                    }
                    track.Operations = hasRate ? Math.Round(opsRate, 1) : null;
                    track.Temperature = hottest;
                    track.Throttle = throttle;
                    track.In.Add(hasRate ? Math.Round(inRate) : null);
                    track.Out.Add(hasRate ? Math.Round(outRate) : null);
                    track.Ops.Add(hasDiskOps ? Math.Round(diskOpsRate, 1) : null);
                    sampled.Add(track);
                }

                // Unplugged devices keep their history (with gaps) until it scrolls out of the window.
                foreach (Track track in _tracks.Values.Where(t => !sampled.Contains(t)))
                {
                    track.Present = false;
                    track.Operations = null;
                    track.Temperature = null;
                    track.Throttle = null;
                    track.In.Add(null);
                    track.Out.Add(null);
                    track.Ops.Add(null);
                }

                if (_times.Count > Capacity)
                {
                    int excess = _times.Count - Capacity;
                    _times.RemoveRange(0, excess);
                    foreach (Track track in _tracks.Values)
                    {
                        track.In.RemoveRange(0, excess);
                        track.Out.RemoveRange(0, excess);
                        track.Ops.RemoveRange(0, excess);
                    }
                }

                foreach (string id in _tracks.Values.Where(t => !t.Present && t.In.All(v => v is null)).Select(t => t.Id).ToList())
                {
                    _tracks.Remove(id);
                }
            }
        }

        private readonly record struct Probe(MeterReading Reading, DriveTemperature? Temperature, DriveThrottle? Throttle);

        private DriveTemperature? TemperatureOf(string diskInterface, TimeSpan now)
        {
            if (_temperatures.TryGetValue(diskInterface, out var cached) && now - cached.ReadAt < TemperatureEvery)
            {
                return cached.Value;
            }

            DriveTemperature? value = ThroughputProbes.ReadTemperature(diskInterface);
            _temperatures[diskInterface] = (value, now);
            return value;
        }

        private DriveThrottle? ThrottleOf(string diskInterface, TimeSpan now)
        {
            _thermal.TryGetValue(diskInterface, out var state);
            if (state.ReadAt == default || now - state.ReadAt >= TemperatureEvery)
            {
                NvmeThermalLog? log = ThroughputProbes.ReadNvmeThermalLog(diskInterface);
                bool rose = log is { } l && state.Log is { } p
                    && (l.LightCount > p.LightCount || l.HeavyCount > p.HeavyCount
                        || l.LightSeconds > p.LightSeconds || l.HeavySeconds > p.HeavySeconds);
                state = (log, now, rose ? now : state.RoseAt);
                _thermal[diskInterface] = state;
            }

            if (state.Log is not { } current)
            {
                return null;
            }

            return new DriveThrottle(
                state.RoseAt is { } rose2 && now - rose2 < ThrottleHold,
                current.LightCount, current.LightSeconds, current.HeavyCount, current.HeavySeconds,
                current.MinutesAboveWarning, current.MinutesAboveCritical);
        }

        private Track TrackFor(TopologyNode node, IReadOnlyList<TopologyNode> path)
        {
            if (!_tracks.TryGetValue(node.Id, out Track? track))
            {
                track = new Track { Id = node.Id };

                // Line the new series up with the shared timeline (the current sample is appended by the caller).
                for (int i = 0; i < _times.Count - 1; i++)
                {
                    track.In.Add(null);
                    track.Out.Add(null);
                    track.Ops.Add(null);
                }

                _tracks[node.Id] = track;
            }

            // Refreshed on every sample: a rescan may have renamed or moved the device.
            track.Label = node.Label;
            track.Icon = node.Icon;
            track.Gen = node.Gen;
            track.Ancestors = path;
            track.Kind = node.Meters.Select(m => m.Kind).Distinct().Count() switch
            {
                1 => node.Meters[0].Kind == MeterKind.Disk ? "disk" : "network",
                _ => "mixed",
            };
            return track;
        }

        // Docks, hubs and controllers: the sum of every measured device behind them.
        private List<ThroughputSeries> BuildGroups()
        {
            Dictionary<string, GroupSum> groups = new(StringComparer.OrdinalIgnoreCase);
            foreach (Track track in _tracks.Values)
            {
                for (int depth = 0; depth < track.Ancestors.Count; depth++)
                {
                    TopologyNode ancestor = track.Ancestors[depth];
                    if (!groups.TryGetValue(ancestor.Id, out GroupSum? group))
                    {
                        group = new GroupSum(ancestor, track.Ancestors.Take(depth).ToList(), _times.Count);
                        groups[ancestor.Id] = group;
                    }

                    group.Add(track);
                }
            }

            return groups.Values
                .OrderBy(g => g.Depth)
                .ThenBy(g => g.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(g => g.Node.Label, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.ToSeries())
                .ToList();
        }

        private static string PathText(IEnumerable<TopologyNode> path) => string.Join(" › ", path.Select(p => p.Label));

        private static string FormatBits(double bitsPerSecond) => bitsPerSecond switch
        {
            >= 1e9 => $"{bitsPerSecond / 1e9:0.#} Gbit/s",
            >= 1e6 => $"{bitsPerSecond / 1e6:0} Mbit/s",
            _ => $"{bitsPerSecond / 1e3:0} kbit/s",
        };

        private sealed class Track
        {
            public required string Id { get; init; }
            public string Label { get; set; } = string.Empty;
            public string Icon { get; set; } = string.Empty;
            public int Gen { get; set; }
            public string Kind { get; set; } = "disk";
            public IReadOnlyList<TopologyNode> Ancestors { get; set; } = [];
            public string Path => PathText(Ancestors);
            public bool Present { get; set; }
            public List<double?> In { get; } = [];
            public List<double?> Out { get; } = [];

            /// <summary>Disk I/O operations per second (reads + writes); null where unknown or not a disk.</summary>
            public List<double?> Ops { get; } = [];
            public long TotalIn { get; set; }
            public long TotalOut { get; set; }
            public double? LinkBytesPerSecond { get; set; }
            public string? LinkLabel { get; set; }
            public double? Operations { get; set; }
            public DriveTemperature? Temperature { get; set; }
            public DriveThrottle? Throttle { get; set; }

            public ThroughputSeries ToSeries() => new(
                Id, Label, Icon, Gen, Kind, Path, Present, 1, [.. In], [.. Out], TotalIn, TotalOut,
                LinkBytesPerSecond, LinkLabel, Operations,
                Temperature?.Celsius, Temperature?.WarningCelsius, Temperature?.CriticalCelsius, Throttle, [.. Ops]);
        }

        private sealed class GroupSum(TopologyNode node, IReadOnlyList<TopologyNode> path, int length)
        {
            private readonly double?[] _in = new double?[length];
            private readonly double?[] _out = new double?[length];
            private readonly double?[] _ops = new double?[length];
            private int _devices;
            private bool _present;
            private long _totalIn;
            private long _totalOut;

            public TopologyNode Node => node;
            public int Depth => path.Count;
            public string Path => PathText(path);

            public void Add(Track track)
            {
                _devices++;
                _present |= track.Present;
                _totalIn += track.TotalIn;
                _totalOut += track.TotalOut;
                for (int i = 0; i < length && i < track.In.Count; i++)
                {
                    if (track.In[i] is { } vIn) { _in[i] = (_in[i] ?? 0) + vIn; }
                    if (track.Out[i] is { } vOut) { _out[i] = (_out[i] ?? 0) + vOut; }
                    if (i < track.Ops.Count && track.Ops[i] is { } vOps) { _ops[i] = (_ops[i] ?? 0) + vOps; }
                }
            }

            public ThroughputSeries ToSeries() => new(
                node.Id, node.Label, node.Icon, node.Gen, "group", Path, _present, _devices,
                _in, _out, _totalIn, _totalOut, node.Link?.BytesPerSecond, node.Link?.Label, null, Ops: _ops);
        }
    }
}
