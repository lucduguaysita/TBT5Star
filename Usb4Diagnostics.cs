using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace TBT5Star
{
    /// <summary>
    /// One USB4 link as the USB4 driver reports it: between a dock or device (a device router) and the port it
    /// is plugged into, on the computer or on another dock.
    /// </summary>
    /// <param name="InstanceId">The device router's instance id ("USB4\VID_8087&amp;PID_5786\…").</param>
    /// <param name="CurrentLaneGbps">Negotiated speed per lane (10, 20, 40); 0 if the link is down.</param>
    /// <param name="Lanes">Lanes in use: 1, 2, or 3 for an asymmetric link.</param>
    /// <param name="UpstreamMaxLaneGbps">Fastest per-lane speed the port it's plugged into supports; 0 if unknown.</param>
    /// <param name="DeviceMaxLaneGbps">Fastest per-lane speed the device's own port supports; 0 if unknown.</param>
    /// <param name="CableAsymmetric">The cable supports asymmetric links (an 80 Gbit/s cable); null if not reported.</param>
    /// <param name="CableClx">The cable supports the link's low-power states; null if not reported.</param>
    /// <param name="Retimers">Retimers in the cable: 0 for a passive cable.</param>
    /// <param name="Tbt3Mode">The link runs in Thunderbolt 3 compatibility mode.</param>
    /// <param name="CableUsb4Version">The driver's raw "CableUsb4Version" field.</param>
    /// <param name="Errors">Header (HEC), flow-control and lane logical-layer errors counted on both ends.</param>
    /// <param name="CableInfo">Raw Intel-specific cable register, logged by the driver for Intel dock and device chips only
    /// (decoded by <see cref="TBT5Star.CableStatus"/>).</param>
    /// <param name="FirmwareVersion">The dock's or device's own firmware (its Thunderbolt controller's), not the cable's.</param>
    /// <param name="DisplayTunnels">DisplayPort tunnels ending at this dock or device: monitors plugged into it.</param>
    /// <param name="DisplayReservedGbps">Bandwidth the connection manager reserved on the USB4 link for those
    /// displays; null when not reported or when it can't be told apart from another dock's.</param>
    /// <param name="DisplayAvailableGbps">The connection manager's estimate of what the displays could get.</param>
    public sealed record Usb4Link(
        string InstanceId,
        string Name,
        int CurrentLaneGbps,
        int Lanes,
        bool Asymmetric,
        int UpstreamMaxLaneGbps,
        int DeviceMaxLaneGbps,
        bool? CableAsymmetric,
        bool? CableClx,
        int Retimers,
        bool Tbt3Mode,
        uint CableUsb4Version,
        ulong Errors,
        uint? CableInfo,
        string? FirmwareVersion,
        int DisplayTunnels = 0,
        double? DisplayReservedGbps = null,
        double? DisplayAvailableGbps = null)
    {
        public int CurrentGbps => CurrentLaneGbps * Lanes;

        /// <summary>"1 display · 13 Gbit/s reserved (up to 35.5)", or null when no display is tunneled here.</summary>
        public string? DisplayText => DisplayTunnels == 0 ? null
            : $"{DisplayTunnels} display{(DisplayTunnels == 1 ? "" : "s")} (DisplayPort tunnel{(DisplayTunnels == 1 ? "" : "s")})"
              + (DisplayReservedGbps is { } r ? $" · {r:0.##} Gbit/s reserved" : string.Empty)
              + (DisplayAvailableGbps is { } a ? $" (up to {a:0.##})" : string.Empty);

        /// <summary><see cref="CableInfo"/> decoded; null when the driver didn't log it.</summary>
        public CableStatus? CableStatus => CableInfo is { } info ? new CableStatus(info) : null;

        /// <summary>The fastest per-lane speed both ends support; 0 if either is unknown.</summary>
        public int BestLaneGbps => UpstreamMaxLaneGbps == 0 || DeviceMaxLaneGbps == 0 ? 0 : Math.Min(UpstreamMaxLaneGbps, DeviceMaxLaneGbps);

        /// <summary>
        /// The driver reported what the cable is: the link is up and it read the cable's capabilities.
        /// Thunderbolt 3 devices log none of the USB4 cable fields, only <see cref="CableInfo"/>.
        /// </summary>
        public bool CableIdentified => CurrentLaneGbps > 0
            && (CableAsymmetric is not null || CableClx is not null || CableUsb4Version != 0 || CableInfo is not null);

        /// <summary>"40 Gbit/s (2 × 20)", "asymmetric: 120 / 40 Gbit/s" or "down".</summary>
        public string LinkText =>
            CurrentLaneGbps == 0 ? "down"
            : Asymmetric ? $"asymmetric: {3 * CurrentLaneGbps} / {CurrentLaneGbps} Gbit/s"
            : $"{CurrentGbps} Gbit/s ({Lanes} × {CurrentLaneGbps})";

        /// <summary>The driver's raw cable values, for comparing cables.</summary>
        public string RawText =>
            $"CableUsb4Version 0x{CableUsb4Version:X}"
            + (CableInfo is { } info ? $" · CableInfo 0x{info:X8}" : string.Empty);

        /// <summary>Everything about the link and its cable, one fact per line, for a tooltip or the console.</summary>
        public string Description =>
            $"Link: {LinkText}\n{Verdict}\nCable: {CableSummary}\nLink errors: {(Errors == 0 ? "none" : Errors.ToString("N0"))}"
            + (DisplayText is { } displays ? $"\nDisplays: {displays}" : string.Empty)
            + $"\n{RawText}";

        /// <summary>The link runs slower, or on fewer lanes, than both ends support: usually the cable.</summary>
        public bool NeedsAttention => CurrentLaneGbps > 0 && ((BestLaneGbps > 0 && CurrentLaneGbps < BestLaneGbps) || Lanes == 1);

        /// <summary>What sets this link's speed, in plain words.</summary>
        public string Verdict =>
            CurrentLaneGbps == 0 ? "The link is down."
            : BestLaneGbps == 0 ? "The speeds the two ends support are not known."
            : CurrentLaneGbps < BestLaneGbps
                ? $"Slower than both ends support ({2 * BestLaneGbps} Gbit/s): check the cable, or try another port."
            : Lanes == 1 ? "Running on one lane only: check the cable."
            : UpstreamMaxLaneGbps < DeviceMaxLaneGbps
                ? $"Full speed for the port it's plugged into. The device supports {2 * DeviceMaxLaneGbps} Gbit/s, the port {2 * UpstreamMaxLaneGbps}."
            : DeviceMaxLaneGbps < UpstreamMaxLaneGbps
                ? $"Full speed for this device. The port supports {2 * UpstreamMaxLaneGbps} Gbit/s."
            : "Full speed: as fast as both ends support.";

        /// <summary>What the cable is, as far as the driver says.</summary>
        public string CableSummary
        {
            get
            {
                List<string> parts = [];
                if (CableStatus?.SpeedText is { } rated)
                {
                    // The cable's own e-marker, as the device's USB-C controller read it: the most direct evidence.
                    parts.Add($"e-marker says {rated}");
                    if (CableAsymmetric is { } asym)
                    {
                        parts.Add(asym ? "supports asymmetric links" : "no asymmetric links");
                    }
                }
                else if (CableAsymmetric == true)
                {
                    parts.Add("80 Gbit/s-capable (supports asymmetric links)");
                }
                else if (CableAsymmetric == false)
                {
                    parts.Add("not 80 Gbit/s-capable (no asymmetric links)");
                }
                parts.Add(Retimers == 0 ? "passive (no retimers)" : $"active ({Retimers} retimer{(Retimers == 1 ? "" : "s")})");
                if (CableStatus?.Optical == true)
                {
                    parts.Add("optical");
                }
                if (CableClx == true)
                {
                    parts.Add("supports low-power states");
                }
                if (Tbt3Mode)
                {
                    parts.Add("Thunderbolt 3 compatibility mode");
                }
                return string.Join(", ", parts);
            }
        }
    }

    /// <summary>
    /// The "CableInfo" dword the USB4 driver logs for Intel dock and device chips (Titan, Goshen and Barlow Ridge): a raw
    /// register of the dock's or device's Thunderbolt controller, undocumented by Microsoft. Every bit seen fits the "data
    /// status" word a USB-C (PD) controller hands to an Intel Thunderbolt chip (Linux tps6598x.h, intel_pmc_mux.c)
    /// and agrees with what the driver reports separately, so it is decoded with that layout: a digest of what
    /// the dock's PD controller found, including the speed declared in the cable's e-marker.
    /// </summary>
    public readonly record struct CableStatus(uint Raw)
    {
        private bool Bit(int n) => (Raw & (1u << n)) != 0;

        /// <summary>A plug is present.</summary>
        public bool Connected => Bit(0);

        /// <summary>The plug sits flipped at this device's end.</summary>
        public bool Flipped => Bit(1);

        /// <summary>An active cable (bit 2, or bit 22 "retimer/redriver").</summary>
        public bool Active => Bit(2) || Bit(22);

        /// <summary>A Thunderbolt 3 connection rather than USB4.</summary>
        public bool Tbt3 => Bit(16);

        /// <summary>An optical cable.</summary>
        public bool Optical => Bit(18);

        /// <summary>A USB4 connection.</summary>
        public bool Usb4 => Bit(23);

        /// <summary>Bits 27:25: the USB PD "USB highest speed" code from the cable's e-marker.</summary>
        public int SpeedCode => (int)((Raw >> 25) & 0x7);

        /// <summary>The cable's rated speed in words; null when the word holds none.</summary>
        public string? SpeedText => !Connected ? null : Tbt3 && !Usb4 ? SpeedCode switch
        {
            // Thunderbolt 3 cable speed codes (its discover-mode VDO): per-lane 10 and 20 Gbit/s, two lanes.
            1 => "5 Gbit/s (USB 3.2 Gen 1)",
            2 => "20 Gbit/s (Thunderbolt 3, 10 per lane)",
            3 => "40 Gbit/s (Thunderbolt 3, 20 per lane)",
            _ => null,
        } : SpeedCode switch
        {
            1 => "5 Gbit/s (USB 3.2 Gen 1)",
            2 => "20 Gbit/s (USB4 Gen 2)",
            3 => "40 Gbit/s (USB4 Gen 3)",
            4 => "80 Gbit/s (USB4 Gen 4)",
            _ => null,
        };

        /// <summary>The USB 2.0 pair is in use alongside the USB4 link.</summary>
        public bool Usb2 => Bit(4);

        /// <summary>Bits 29:28: the cable generation (Thunderbolt 3 discover-mode field; 1 = rounded data rates).</summary>
        public int Generation => (int)((Raw >> 28) & 0x3);

        /// <summary>What the device's USB-C controller found, one labelled fact per entry, for display.</summary>
        public IEnumerable<(string Label, string Value)> Facts
        {
            get
            {
                if (!Connected)
                {
                    yield return ("Plug", "not detected");
                    yield break;
                }
                yield return ("Rated speed", SpeedText ?? $"not declared (code {SpeedCode})");
                yield return ("Construction", (Active ? "active" : "passive") + (Optical ? ", optical" : ", copper"));
                yield return ("Connection", Usb4 ? "USB4" : Tbt3 ? "Thunderbolt 3" : "neither USB4 nor Thunderbolt 3");
                yield return ("USB 2.0 pair", Usb2 ? "in use" : "not in use");
                yield return ("Plug at this end", Flipped ? "flipped" : "not flipped");
                yield return ("Cable generation", Generation switch
                {
                    0 => "0 (non-rounded data rates)",
                    1 => "1 (rounded data rates)",
                    _ => Generation.ToString(),
                });
            }
        }
    }

    /// <summary>
    /// Reads link and cable details from Windows' USB4 driver. These are only in the driver's trace events
    /// (TraceLogging), and starting a trace session needs administrator rights. Enabling the providers makes
    /// the driver re-send ("rundown") the current state of every router and port, so a short session is enough.
    /// </summary>
    public sealed class Usb4Diagnostics(ILogger<Usb4Diagnostics> logger)
    {
        // Microsoft.Windows.USB.USB4.DeviceRouter and .HostRouter: GUIDs derived from those names, as in the driver files.
        private static readonly Guid DeviceRouterProvider = new("ae795d36-2b11-5efb-c7e0-5d552bc55d6c");
        private static readonly Guid HostRouterProvider = new("575ba31f-2b45-58c2-64fd-f5dc757b6137");

        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

        private readonly SemaphoreSlim _gate = new(1, 1);
        private IReadOnlyList<Usb4Link>? _cached;
        private DateTime _cachedAt;

        /// <summary>True when the details can be read: TBT5Star is running as administrator.</summary>
        public bool Available => Elevation.IsElevated;

        /// <summary>Why the last read failed, if it did.</summary>
        public string? Error { get; private set; }

        /// <summary>The USB4 links, read again if the last read is more than a few seconds old. Null when unavailable.</summary>
        public async Task<IReadOnlyList<Usb4Link>?> GetLinksAsync(CancellationToken cancel)
        {
            if (!Available)
            {
                return null;
            }

            await _gate.WaitAsync(cancel);
            try
            {
                if (_cached is null || DateTime.UtcNow - _cachedAt > CacheFor)
                {
                    List<TraceRecord> events = await Task.Run(Capture, cancel);
                    _cached = Parse(events);
                    _cachedAt = DateTime.UtcNow;
                    Error = null;
                }
                return _cached;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Could not read the USB4 driver's trace events");
                Error = e.Message;
                return null;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>The links in a saved trace (.etl) of the same providers, e.g. one recorded with logman.</summary>
        public static IReadOnlyList<Usb4Link> ReadTraceFile(string etlPath)
        {
            List<TraceRecord> events = [];
            using var source = new ETWTraceEventSource(etlPath);
            Collect(source, events);
            source.Process();
            return Parse(events);
        }

        private sealed record TraceRecord(string Name, Dictionary<string, object?> Fields);

        private static void Collect(TraceEventDispatcher source, List<TraceRecord> events)
        {
            source.Dynamic.All += e =>
            {
                if (e.ProviderGuid != DeviceRouterProvider && e.ProviderGuid != HostRouterProvider)
                {
                    return;
                }

                // The event object is reused for the next event: copy what's needed now.
                var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < e.PayloadNames.Length; i++)
                {
                    fields[e.PayloadNames[i]] = e.PayloadValue(i);
                }
                lock (events)
                {
                    events.Add(new TraceRecord(e.EventName, fields));
                }
            };
        }

        private static List<TraceRecord> Capture()
        {
            List<TraceRecord> events = [];
            using var session = new TraceEventSession($"TBT5Star-USB4-{Environment.ProcessId}") { StopOnDispose = true };
            Collect(session.Source, events);

            Task processing = Task.Run(() => session.Source.Process());
            session.EnableProvider(DeviceRouterProvider, TraceEventLevel.Verbose, ulong.MaxValue);
            session.EnableProvider(HostRouterProvider, TraceEventLevel.Verbose, ulong.MaxValue);
            // The rundown is written at once; stopping the session hands over whatever is still buffered.
            Thread.Sleep(750);
            session.Stop();
            processing.Wait(TimeSpan.FromSeconds(5));

            lock (events)
            {
                return [.. events];
            }
        }

        private static List<Usb4Link> Parse(List<TraceRecord> events)
        {
            // Routers and ports are re-sent once per enabled provider: keep the last copy of each.
            Dictionary<string, TraceRecord> routers = [];
            Dictionary<string, TraceRecord> ports = [];
            Dictionary<string, TraceRecord> dpAdapters = [];
            Dictionary<string, TraceRecord> dpAllocations = [];
            foreach (TraceRecord e in events)
            {
                string router = $"{Number(e, "DomainID")}/{Route(e, "TopologyID")}";
                if (e.Name.EndsWith("DeviceRouterInformation", StringComparison.Ordinal))
                {
                    routers[router] = e;
                }
                else if (e.Name.EndsWith("PortInformation", StringComparison.Ordinal))
                {
                    ports[$"{router}/{Number(e, "Lane0AdapterNumber")}"] = e;
                }
                else if (e.Name.EndsWith("DPAdapterInformation", StringComparison.Ordinal))
                {
                    dpAdapters[$"{router}/{Number(e, "AdapterNumber")}"] = e;
                }
                else if (e.Name.EndsWith("DPBandwidthAllocation", StringComparison.Ordinal))
                {
                    dpAllocations[$"{Number(e, "DomainID")}/{Number(e, "AdapterNumber")}"] = e;
                }
            }

            // A DisplayPort OUT adapter in a tunnel is a monitor plugged into that dock or device. The bandwidth is
            // logged per DisplayPort IN adapter of the computer, so it can be credited to a dock only when every
            // display tunnel in that domain ends at that one dock.
            Dictionary<string, int> displayTunnels = dpAdapters.Values
                .Where(a => Number(a, "IsDPOut") != 0 && Number(a, "IsTunneled") != 0)
                .GroupBy(a => $"{Number(a, "DomainID")}/{Route(a, "TopologyID")}")
                .ToDictionary(g => g.Key, g => g.Count());

            List<Usb4Link> links = [];
            foreach ((string key, TraceRecord router) in routers)
            {
                string route = Route(router, "TopologyID");
                if (IsHost(route))
                {
                    continue; // the computer's own (root) router has no upstream link
                }

                ulong domain = Number(router, "DomainID");
                TraceRecord? up = ports.Values.FirstOrDefault(p =>
                    Number(p, "DomainID") == domain && Route(p, "TopologyID") == route && Number(p, "IsDFP") == 0);
                TraceRecord? parentPort = ports.Values.FirstOrDefault(p =>
                    Number(p, "DomainID") == domain && Number(p, "IsDFP") != 0 && Route(p, "DownstreamRouterTopologyID") == route);
                if (up is null)
                {
                    continue;
                }

                uint width = (uint)Number(up, "NegotiatedLinkWidth");
                string vendor = Text(router, "AsciiVendorName");
                string model = Text(router, "AsciiModelName");
                ulong errors = ErrorCount(up) + (parentPort is null ? 0 : ErrorCount(parentPort));

                int displays = displayTunnels.GetValueOrDefault($"{domain}/{route}");
                bool sole = displayTunnels.Count(t => t.Key.StartsWith($"{domain}/", StringComparison.Ordinal)) == 1;
                List<TraceRecord> allocations = dpAllocations.Values.Where(a => Number(a, "DomainID") == domain).ToList();

                links.Add(new Usb4Link(
                    InstanceId: Text(router, "DeviceInstancePath"),
                    Name: $"{vendor} {model}".Trim(),
                    CurrentLaneGbps: LinkSpeeds.Usb4LaneGbps((uint)Number(up, "CurrentLinkSpeed")),
                    Lanes: width switch { 0x1 => 1, 0x2 => 2, 0x4 or 0x8 => 3, _ => 0 },
                    Asymmetric: width is 0x4 or 0x8,
                    UpstreamMaxLaneGbps: parentPort is null ? 0 : LinkSpeeds.Usb4FastestLaneGbps((uint)Number(parentPort, "SupportedLinkSpeeds")),
                    DeviceMaxLaneGbps: LinkSpeeds.Usb4FastestLaneGbps((uint)Number(up, "SupportedLinkSpeeds")),
                    CableAsymmetric: Has(up, "CableAsymmetricSupport") ? Number(up, "CableAsymmetricSupport") != 0 : null,
                    CableClx: Has(up, "CableCLxSupport") ? Number(up, "CableCLxSupport") != 0 : null,
                    Retimers: (int)Number(up, "NumberOfRetimers"),
                    Tbt3Mode: Number(up, "Tbt3CompatibleMode") != 0,
                    CableUsb4Version: (uint)Number(up, "CableUsb4Version"),
                    Errors: errors,
                    CableInfo: Has(router, "CableInfo") && Number(router, "CableInfo") != 0 ? (uint)Number(router, "CableInfo") : null,
                    FirmwareVersion: Has(router, "DeviceFirmwareVersion") ? $"0x{Number(router, "DeviceFirmwareVersion"):X}" : null,
                    DisplayTunnels: displays,
                    DisplayReservedGbps: displays > 0 && sole ? DpGbps(allocations, "AllocatedBandwidthInDpUnits") : null,
                    DisplayAvailableGbps: displays > 0 && sole ? DpGbps(allocations, "EstimatedBandwidthInDpUnits") : null));
            }

            return links;
        }

        private static ulong ErrorCount(TraceRecord port) =>
            Number(port, "HECErrors") + Number(port, "FlowControlError")
            + Number(port, "Lane0AdapterLogicalLayerErrors") + Number(port, "Lane1AdapterLogicalLayerErrors");

        private static bool Has(TraceRecord e, string field) => e.Fields.ContainsKey(field);

        private static ulong Number(TraceRecord e, string field)
        {
            if (!e.Fields.TryGetValue(field, out object? value) || value is null)
            {
                return 0;
            }

            try
            {
                return value switch
                {
                    bool b => b ? 1UL : 0UL,
                    int i => unchecked((uint)i), // TraceEvent hands 32-bit unsigned fields over as int
                    long l => unchecked((ulong)l),
                    _ => Convert.ToUInt64(value, System.Globalization.CultureInfo.InvariantCulture),
                };
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
            {
                return 0;
            }
        }

        private static string Text(TraceRecord e, string field) =>
            e.Fields.TryGetValue(field, out object? value) ? value?.ToString()?.Trim() ?? string.Empty : string.Empty;

        // A router's place in the USB4 tree: a short array of port numbers (all zero for the host's own router).
        private static string Route(TraceRecord e, string field) =>
            e.Fields.TryGetValue(field, out object? value) && value is System.Collections.IEnumerable items and not string
                ? string.Join(".", items.Cast<object>())
                : Number(e, field).ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// The sum of a DisplayPort bandwidth field over the computer's DisplayPort IN adapters, in Gbit/s; null if
        /// none reported it. The unit is set by each adapter's granularity: 0 = 0.25, 1 = 0.5, 2 = 1 Gbit/s (USB4 spec).
        /// </summary>
        private static double? DpGbps(List<TraceRecord> allocations, string field)
        {
            double total = 0;
            bool any = false;
            foreach (TraceRecord a in allocations.Where(a => Has(a, field)))
            {
                total += Number(a, field) * (Number(a, "Granularity") switch { 0 => 0.25, 1 => 0.5, _ => 1.0 });
                any = true;
            }
            return any ? total : null;
        }

        private static bool IsHost(string route) => route.Split('.').All(part => part == "0");
    }
}
