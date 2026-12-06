using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace TBT5Star
{
    /// <summary>
    /// One USB Power Delivery "power data object": a voltage / current (or power) offer, as a charger, dock or
    /// the PC lists them in its Source_Capabilities message (USB PD 3.2, section 6.4.1).
    /// </summary>
    public readonly record struct PowerDataObject(uint Raw)
    {
        /// <summary>Bits 31:30: 0 fixed, 1 battery, 2 variable, 3 augmented (programmable).</summary>
        public int Type => (int)(Raw >> 30);

        /// <summary>For an augmented PDO, bits 29:28: 0 SPR PPS, 1 EPR AVS, 2 SPR AVS.</summary>
        public int AugmentedType => (int)((Raw >> 28) & 0x3);

        private uint Field(int high, int low) => (Raw >> low) & ((1u << (high - low + 1)) - 1);

        /// <summary>The lowest voltage offered, in volts (the only one, for a fixed PDO).</summary>
        public double MinVolts => Type switch
        {
            0 => Field(19, 10) * 0.05,
            1 or 2 => Field(19, 10) * 0.05,
            _ => AugmentedType switch
            {
                0 or 1 => Field(15, 8) * 0.1,
                _ => 9,  // SPR AVS: 9 V to 15 / 20 V
            },
        };

        /// <summary>The highest voltage offered, in volts.</summary>
        public double MaxVolts => Type switch
        {
            0 => Field(19, 10) * 0.05,
            1 or 2 => Field(29, 20) * 0.05,
            _ => AugmentedType switch
            {
                0 => Field(24, 17) * 0.1,
                1 => Field(25, 17) * 0.1,
                _ => Field(9, 0) > 0 ? 20 : 15,
            },
        };

        /// <summary>The highest current offered, in amperes; null when the offer is in watts (battery, EPR AVS).</summary>
        public double? MaxAmps => Type switch
        {
            0 or 2 => Field(9, 0) * 0.01,
            1 => null,
            _ => AugmentedType switch
            {
                0 => Field(6, 0) * 0.05,
                1 => null,
                _ => Math.Max(Field(19, 10), Field(9, 0)) * 0.01,
            },
        };

        /// <summary>The most power the offer allows, in watts.</summary>
        public double MaxWatts => Type switch
        {
            1 => Field(9, 0) * 0.25,
            3 when AugmentedType == 1 => Field(7, 0),
            _ => MaxVolts * (MaxAmps ?? 0),
        };

        /// <summary>A fixed PDO above 20 V: only offered in Extended Power Range (EPR, up to 240 W).</summary>
        public bool IsEpr => (Type == 0 && MaxVolts > 20.5) || (Type == 3 && AugmentedType == 1);

        public string Kind => Type switch
        {
            0 => "fixed",
            1 => "battery",
            2 => "variable",
            _ => AugmentedType switch { 0 => "PPS", 1 => "EPR AVS", 2 => "SPR AVS", _ => "reserved" },
        };

        /// <summary>"20 V · 3.25 A (65 W)", "PPS 3.3–21 V · 3 A (63 W)".</summary>
        public string Text
        {
            get
            {
                if (Raw == 0)
                {
                    return "empty";
                }
                string volts = MinVolts == MaxVolts ? $"{V(MaxVolts)} V" : $"{V(MinVolts)}–{V(MaxVolts)} V";
                string prefix = Type == 0 ? string.Empty : $"{Kind} ";
                string limit = MaxAmps is { } a ? $"{a.ToString("0.##", CultureInfo.InvariantCulture)} A ({W(MaxWatts)} W)" : $"{W(MaxWatts)} W";
                return $"{prefix}{volts} · {limit}";
            }
        }

        /// <summary>The first (5 V fixed) PDO carries flags about the port itself.</summary>
        public IEnumerable<string> FirstPdoFlags
        {
            get
            {
                if (Type != 0)
                {
                    yield break;
                }
                if ((Raw & (1u << 29)) != 0) { yield return "dual-role power"; }
                if ((Raw & (1u << 27)) != 0) { yield return "unconstrained power (mains)"; }
                if ((Raw & (1u << 26)) != 0) { yield return "USB data"; }
                if ((Raw & (1u << 25)) != 0) { yield return "dual-role data"; }
                if ((Raw & (1u << 23)) != 0) { yield return "EPR capable"; }
            }
        }

        private static string V(double volts) => volts.ToString("0.##", CultureInfo.InvariantCulture);

        private static string W(double watts) => watts.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>What the PC's power policy told Windows' charge arbitration about a charging input (UcmCx "CadUpdate").</summary>
    /// <param name="Voltage">As logged; millivolts on the systems seen so far (see <see cref="Volts"/>).</param>
    /// <param name="MaxCurrent">As logged; milliamperes.</param>
    public sealed record ChargeInput(ulong PortId, ulong SourceId, uint PortType, uint Flags, uint MaxCurrent, uint Voltage, DateTime Time)
    {
        // Undocumented units: a value above 1000 can only be millivolts / milliamperes.
        public double Volts => Voltage > 1000 ? Voltage / 1000.0 : Voltage;

        public double Amps => MaxCurrent > 100 ? MaxCurrent / 1000.0 : MaxCurrent;

        public double Watts => Volts * Amps;

        public bool HasPower => Voltage > 0 && MaxCurrent > 0;

        /// <summary>"20 V · 3.25 A (65 W)", or "none" when the input carries no power (unplugged).</summary>
        public string Text => !HasPower ? "none"
            : string.Create(CultureInfo.InvariantCulture, $"{Volts:0.##} V · {Amps:0.##} A ({Watts:0.#} W)");

        public string RawText => $"PortId {PortId} · SourceId {SourceId} · PortType {PortType} · Flags 0x{Flags:X} · MaxCurrent {MaxCurrent} · Voltage {Voltage}";
    }

    /// <summary>One USB-C connector as Windows' USB Connector Manager (UcmCx) reported it since TBT5Star started listening.</summary>
    /// <remarks>
    /// The enum values are those of Windows' ucmtypes.h (UCM_TYPEC_PARTNER starts at -1 for "invalid"). The raw
    /// numbers are kept in <see cref="UsbCPowerEvent"/> so a wrong guess can be spotted.
    /// </remarks>
    public sealed record UsbCConnector(
        ulong ConnectorId,
        DateTime LastChange,
        bool? PdSupported = null,
        uint? SupportedOperatingModes = null,
        uint? SupportedSourcing = null,
        bool? Attached = null,
        int? PartnerType = null,
        int? CurrentAdvertisement = null,
        int? ChargingState = null,
        int? PdConnState = null,
        int? PowerRole = null,
        int? DataRole = null,
        IReadOnlyList<PowerDataObject>? PartnerSourceCaps = null,
        IReadOnlyList<PowerDataObject>? LocalSourceCaps = null,
        ChargeInput? Charge = null,
        IReadOnlyList<(ushort Svid, uint Mode)>? AltModes = null)
    {
        public string Name => $"USB-C connector {ConnectorId}";

        public string AttachText => Attached switch
        {
            true => PartnerText,
            false => "nothing connected",
            null => "not reported",
        };

        public string PartnerText => PartnerType switch
        {
            0 => "a device (this PC is the USB host)",
            1 => "a host, charger or dock",
            2 => "a powered cable, no device",
            3 => "a powered cable and a device",
            4 => "an audio accessory",
            5 => "a debug accessory",
            null => "something (type not reported)",
            _ => $"partner type {PartnerType}",
        };

        /// <summary>The 5 V current advertised on the CC wire before (or without) Power Delivery.</summary>
        public string? TypeCCurrentText => CurrentAdvertisement switch
        {
            1 => "default USB (0.5 / 0.9 A)",
            2 => "1.5 A at 5 V",
            3 => "3 A at 5 V",
            _ => null,
        };

        public string? ChargingText => ChargingState switch
        {
            1 => "not charging",
            2 => "charging normally",
            3 => "charging slowly",
            4 => "trickle charging",
            _ => null,
        };

        /// <summary>The charger can't keep up: Windows' "slow charger" notice.</summary>
        public bool ChargingNeedsAttention => ChargingState is 3 or 4;

        public string? PdText => PdConnState switch
        {
            1 => "not supported by the other end (USB-C current only)",
            2 => "negotiation failed",
            3 => "contract negotiated",
            _ => null,
        };

        public string? PowerRoleText => PowerRole switch
        {
            1 => "this PC takes power (sink)",
            2 => "this PC gives power (source)",
            _ => null,
        };

        public string? DataRoleText => DataRole switch
        {
            1 => "device (UFP)",
            2 => "host (DFP)",
            _ => null,
        };

        /// <summary>The best the other end offers, from its source capabilities.</summary>
        public double? PartnerMaxWatts => PartnerSourceCaps is { Count: > 0 } caps ? caps.Max(p => p.MaxWatts) : null;

        /// <summary>What is known about the connector, one labelled fact per entry, for display.</summary>
        public IEnumerable<(string Label, string Value)> Facts
        {
            get
            {
                yield return ("Connected", AttachText);
                if (PowerRoleText is { } power) { yield return ("Power", power); }
                if (Charge is { HasPower: true } charge) { yield return ("Contract", charge.Text); }
                if (PdText is { } pd) { yield return ("Power Delivery", pd); }
                if (ChargingText is { } charging) { yield return ("Charging", charging); }
                if (Attached == true && TypeCCurrentText is { } current) { yield return ("USB-C current", current); }
                if (PartnerSourceCaps is { Count: > 0 } offers)
                {
                    string flags = string.Join(", ", offers[0].FirstPdoFlags);
                    yield return ("Other end offers", string.Join("; ", offers.Select(p => p.Text))
                        + string.Create(CultureInfo.InvariantCulture, $" (up to {PartnerMaxWatts:0.#} W{(offers.Any(p => p.IsEpr) ? ", EPR" : "")})")
                        + (flags.Length > 0 ? $" · {flags}" : string.Empty));
                }
                if (LocalSourceCaps is { Count: > 0 } own)
                {
                    yield return ("This PC offers", string.Join("; ", own.Select(p => p.Text)));
                }
                if (DataRoleText is { } data) { yield return ("Data role", data); }
                if (AltModes is { Count: > 0 }) { yield return ("Alternate modes", string.Join(", ", AltModeTexts)); }
                if (PdSupported is { } supported) { yield return ("Port supports PD", supported ? "yes" : "no"); }
            }
        }

        public IEnumerable<string> AltModeTexts => (AltModes ?? []).Select(m => (m.Svid switch
        {
            0xFF01 => "DisplayPort",
            0x8087 => "Thunderbolt",
            0xFF00 => "USB PD standard",
            _ => $"SVID 0x{m.Svid:X4}",
        }) + $" (mode {m.Mode})");
    }

    /// <summary>The USB-C power picture as text, for the console.</summary>
    public static class UsbCPowerText
    {
        public static IEnumerable<string> Describe(UsbCPowerState state)
        {
            IReadOnlyList<UsbCConnector> connectors = state.Connectors;
            if (connectors.Count == 0)
            {
                yield return "No USB-C connector reported anything.";
            }
            foreach (UsbCConnector c in connectors)
            {
                yield return c.Name;
                foreach (var (label, value) in c.Facts)
                {
                    yield return $"  {label}: {value}";
                }
                if (c.Charge is { } charge)
                {
                    yield return $"  Raw charge input: {charge.RawText}";
                }
            }
            foreach (ChargeInput input in state.OtherChargeInputs)
            {
                yield return $"Charging input {input.PortId}: {input.Text}";
                yield return $"  Raw: {input.RawText}";
            }
        }
    }

    /// <summary>One event from the UCM drivers, for the raw view.</summary>
    public sealed record UsbCPowerEvent(DateTime Time, string Name, string Fields);

    /// <summary>The PC's batteries, summed, as Windows reports them to anyone (no administrator rights needed).</summary>
    public sealed record BatteryState(bool AcOnline, bool BatteryPresent, bool Charging, bool Discharging, int RateMilliwatts, uint RemainingMwh, uint MaxMwh)
    {
        public string Text
        {
            get
            {
                string source = AcOnline ? "On external power" : "On battery";
                if (!BatteryPresent)
                {
                    return AcOnline ? "On external power (no battery)" : "No battery";
                }
                string percent = MaxMwh > 0 ? $" · battery {100.0 * RemainingMwh / MaxMwh:0}%" : string.Empty;
                string rate = Charging && RateMilliwatts > 0 ? string.Create(CultureInfo.InvariantCulture, $", charging at {RateMilliwatts / 1000.0:0.#} W")
                    : Discharging && RateMilliwatts < 0 ? string.Create(CultureInfo.InvariantCulture, $", using {-RateMilliwatts / 1000.0:0.#} W")
                    : AcOnline ? ", not charging" : string.Empty;
                return source + percent + rate;
            }
        }

        /// <summary>CallNtPowerInformation(SystemBatteryState); null if it fails.</summary>
        public static BatteryState? Read()
        {
            try
            {
                if (CallNtPowerInformation(SystemBatteryState, IntPtr.Zero, 0, out SYSTEM_BATTERY_STATE s, (uint)Marshal.SizeOf<SYSTEM_BATTERY_STATE>()) != 0)
                {
                    return null;
                }
                return new BatteryState(s.AcOnLine != 0, s.BatteryPresent != 0, s.Charging != 0, s.Discharging != 0,
                    unchecked((int)s.Rate), s.RemainingCapacity, s.MaxCapacity);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }

        private const int SystemBatteryState = 5;

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_BATTERY_STATE
        {
            public byte AcOnLine;
            public byte BatteryPresent;
            public byte Charging;
            public byte Discharging;
            public byte Spare1;
            public byte Spare2;
            public byte Spare3;
            public byte Tag;
            public uint MaxCapacity;
            public uint RemainingCapacity;
            public uint Rate;
            public uint EstimatedTime;
            public uint DefaultAlert1;
            public uint DefaultAlert2;
        }

        [DllImport("powrprof.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputLength, out SYSTEM_BATTERY_STATE output, uint outputLength);
    }

    /// <summary>
    /// The USB-C connectors' state, folded from the trace events of Windows' USB Connector Manager (UcmCx.sys).
    /// Pure: fed by <see cref="PowerDeliveryMonitor"/> live or from a saved trace, and by the tests.
    /// </summary>
    public sealed class UsbCPowerState
    {
        private const int MaxEvents = 200;

        private readonly object _gate = new();
        private readonly Dictionary<ulong, UsbCConnector> _connectors = [];
        private readonly Dictionary<ulong, ChargeInput> _charges = [];
        private readonly LinkedList<UsbCPowerEvent> _events = new();

        /// <summary>Folds one event in. Returns true when it was one of the events this class understands.</summary>
        public bool Apply(string eventName, IReadOnlyDictionary<string, object?> fields, DateTime time)
        {
            string name = eventName.Contains('/') ? eventName[(eventName.LastIndexOf('/') + 1)..] : eventName;
            lock (_gate)
            {
                _events.AddLast(new UsbCPowerEvent(time, name, string.Join(" · ", fields
                    .Where(f => f.Key != "PartA_PrivTags")
                    .Select(f => $"{f.Key} {FieldText(f.Value)}"))));
                while (_events.Count > MaxEvents)
                {
                    _events.RemoveFirst();
                }

                if (name == "CadUpdate")
                {
                    var charge = new ChargeInput(Number(fields, "PortId"), Number(fields, "SourceId"), (uint)Number(fields, "PortType"),
                        (uint)Number(fields, "Flags"), (uint)Number(fields, "MaxCurrent"), (uint)Number(fields, "Voltage"), time);
                    _charges[charge.PortId] = charge;
                    if (_connectors.TryGetValue(charge.PortId, out UsbCConnector? owner))
                    {
                        _connectors[charge.PortId] = owner with { Charge = charge, LastChange = time };
                    }
                    return true;
                }

                if (!fields.ContainsKey("ConnectorId"))
                {
                    return false;
                }
                ulong id = Number(fields, "ConnectorId");
                UsbCConnector c = _connectors.TryGetValue(id, out UsbCConnector? known)
                    ? known with { LastChange = time }
                    : new UsbCConnector(id, time, Charge: _charges.GetValueOrDefault(id));

                UsbCConnector? updated = name switch
                {
                    "UcmConnectorCreate" => c with
                    {
                        PdSupported = Has(fields, "IsPdSupported") ? Number(fields, "IsPdSupported") != 0 : c.PdSupported,
                        SupportedOperatingModes = Has(fields, "SupportedOperatingModes") ? (uint)Number(fields, "SupportedOperatingModes") : c.SupportedOperatingModes,
                        SupportedSourcing = Has(fields, "SupportedPowerSourcingCapabilities") ? (uint)Number(fields, "SupportedPowerSourcingCapabilities") : c.SupportedSourcing,
                    },
                    "UcmConnectorTypeCAttach" => c with
                    {
                        Attached = true,
                        PartnerType = Signed(fields, "PortPartnerType") ?? c.PartnerType,
                        CurrentAdvertisement = Signed(fields, "CurrentAdvertisement") ?? c.CurrentAdvertisement,
                        ChargingState = Signed(fields, "ChargingState") ?? c.ChargingState,
                    },
                    "UcmConnectorTypeCDetach" => new UsbCConnector(id, time, c.PdSupported, c.SupportedOperatingModes, c.SupportedSourcing, Attached: false, Charge: c.Charge),
                    "UcmConnectorTypeCCurrentAdChanged" => c with { CurrentAdvertisement = Signed(fields, "CurrentAdvertisement") ?? c.CurrentAdvertisement },
                    "UcmConnectorChargingStateChanged" => c with { ChargingState = Signed(fields, "ChargingState") ?? c.ChargingState },
                    "UcmConnectorPdConnectionStateChangedInternal" or "UcmConnectorPdConnectionStateChanged" => c with
                    {
                        PdConnState = Signed(fields, "PdConnState") ?? c.PdConnState,
                        ChargingState = Signed(fields, "ChargingState") ?? c.ChargingState,
                    },
                    "UcmConnectorPdPartnerSourceCaps" => c with { PartnerSourceCaps = Pdos(fields) },
                    "UcmConnectorPdSourceCaps" => c with { LocalSourceCaps = Pdos(fields) },
                    "UcmConnectorPowerDirectionChanged" => Number(fields, "Success") == 0 && Has(fields, "Success") ? c
                        : c with { PowerRole = Signed(fields, "PowerRoleChangedTo") ?? c.PowerRole },
                    "EvtPolicyManagerSetPowerRole" => c with { PowerRole = Signed(fields, "PowerRole") ?? c.PowerRole },
                    "UcmConnectorDataDirectionChanged" => Number(fields, "Success") == 0 && Has(fields, "Success") ? c
                        : c with { DataRole = Signed(fields, "CurrentDataRole") ?? c.DataRole },
                    "UcmConnectorAlternateModeEntered" => c with
                    {
                        AltModes = [.. (c.AltModes ?? []).Where(m => m.Svid != (ushort)Number(fields, "SVID")), ((ushort)Number(fields, "SVID"), (uint)Number(fields, "Mode"))],
                    },
                    "UcmConnectorAlternateModeExited" => c with
                    {
                        AltModes = [.. (c.AltModes ?? []).Where(m => m.Svid != (ushort)Number(fields, "SVID"))],
                    },
                    _ => null,
                };
                if (updated is null)
                {
                    // Seen, but nothing to fold (a policy decision, a WNF publication): still a connector that exists.
                    _connectors.TryAdd(id, c);
                    return false;
                }
                _connectors[id] = updated;
                return true;
            }
        }

        public IReadOnlyList<UsbCConnector> Connectors
        {
            get
            {
                lock (_gate)
                {
                    return [.. _connectors.Values.OrderBy(c => c.ConnectorId)];
                }
            }
        }

        /// <summary>Charging inputs not matched to a connector by id.</summary>
        public IReadOnlyList<ChargeInput> OtherChargeInputs
        {
            get
            {
                lock (_gate)
                {
                    return [.. _charges.Values.Where(c => !_connectors.ContainsKey(c.PortId)).OrderBy(c => c.PortId)];
                }
            }
        }

        /// <summary>The most recent events, newest first.</summary>
        public IReadOnlyList<UsbCPowerEvent> Events
        {
            get
            {
                lock (_gate)
                {
                    return [.. _events.Reverse()];
                }
            }
        }

        internal static IReadOnlyList<PowerDataObject> Pdos(IReadOnlyDictionary<string, object?> fields)
        {
            int count = (int)Number(fields, "PdoCount");
            List<uint> words = [];
            if (fields.TryGetValue("PDOs", out object? value) && value is not null)
            {
                switch (value)
                {
                    case byte[] bytes:
                        for (int i = 0; i + 4 <= bytes.Length; i += 4)
                        {
                            words.Add(BitConverter.ToUInt32(bytes, i));
                        }
                        break;
                    case System.Collections.IEnumerable items and not string:
                        foreach (object item in items)
                        {
                            words.Add((uint)ToNumber(item));
                        }
                        break;
                    default:
                        words.Add((uint)ToNumber(value));
                        break;
                }
            }
            if (count > 0 && words.Count > count)
            {
                words.RemoveRange(count, words.Count - count);
            }
            return [.. words.Where(w => w != 0).Select(w => new PowerDataObject(w))];
        }

        private static bool Has(IReadOnlyDictionary<string, object?> fields, string name) => fields.ContainsKey(name);

        private static int? Signed(IReadOnlyDictionary<string, object?> fields, string name) =>
            fields.TryGetValue(name, out object? v) && v is not null ? unchecked((int)ToNumber(v)) : null;

        internal static ulong Number(IReadOnlyDictionary<string, object?> fields, string name) =>
            fields.TryGetValue(name, out object? v) && v is not null ? ToNumber(v) : 0;

        private static ulong ToNumber(object value)
        {
            try
            {
                return value switch
                {
                    bool b => b ? 1UL : 0UL,
                    int i => unchecked((uint)i),
                    long l => unchecked((ulong)l),
                    sbyte s => unchecked((byte)s),
                    short s => unchecked((ushort)s),
                    _ => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
                };
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
            {
                return 0;
            }
        }

        private static string FieldText(object? value) => value switch
        {
            null => "null",
            byte[] bytes => Convert.ToHexString(bytes),
            System.Collections.IEnumerable items and not string => "[" + string.Join(", ", items.Cast<object>().Select(i => $"0x{ToNumber(i):X}")) + "]",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    /// <summary>
    /// Listens to Windows' USB Connector Manager (UcmCx.sys, used by the UCSI and TCPCI USB-C drivers) for the
    /// USB-C power picture: what is attached, the Power Delivery offers (source capabilities) of the other end,
    /// the charging state and the contract handed to the charging driver. These are only in the driver's
    /// TraceLogging events, undocumented, need administrator rights, and are sent when something changes, not
    /// on request: TBT5Star listens for its whole run and shows what changed since it started.
    /// </summary>
    public sealed class PowerDeliveryMonitor(ILogger<PowerDeliveryMonitor> logger, LiveEvents live) : IHostedService, IDisposable
    {
        // GUIDs written in UcmCx.sys next to the provider names (not derived from the names).
        internal static readonly Guid ClassExtensionProvider = new("11434984-9ab6-57f0-fc34-df79ea15c255"); // Microsoft.Windows.UCM.ClassExtension
        internal static readonly Guid PolicyManagerProvider = new("3babe443-ebd4-4cce-80d7-20f880c7550e");  // Microsoft.Windows.UCM.PolicyManager

        private const string SessionName = "TBT5Star-USB-C-Power";

        private TraceEventSession? _session;
        private Thread? _thread;
        private DateTime _lastPublish;

        public UsbCPowerState State { get; } = new();

        /// <summary>True when the events can be read: TBT5Star is running as administrator.</summary>
        public static bool Available => Elevation.IsElevated;

        /// <summary>
        /// Windows manages at least one USB-C port itself: its USB Connector Manager (UcmCx.sys) is loaded, which happens
        /// only when a UCSI or TCPCI device is present. On PCs whose USB-C ports are run by firmware alone (many desktops,
        /// Thunderbolt add-in cards) it never loads and there are no events to wait for. Readable without administrator rights.
        /// </summary>
        public static bool WindowsManagesUsbC => _windowsManagesUsbC.Value;

        private static readonly Lazy<bool> _windowsManagesUsbC = new(() => LoadedDrivers().Contains("UcmCx.sys", StringComparer.OrdinalIgnoreCase));

        /// <summary>The file names of the kernel drivers loaded now (EnumDeviceDrivers); empty if they can't be listed.</summary>
        internal static IReadOnlyList<string> LoadedDrivers()
        {
            try
            {
                IntPtr[] bases = new IntPtr[1024];
                if (!EnumDeviceDrivers(bases, (uint)(bases.Length * IntPtr.Size), out uint needed))
                {
                    return [];
                }
                if (needed > bases.Length * IntPtr.Size)
                {
                    bases = new IntPtr[needed / IntPtr.Size];
                    if (!EnumDeviceDrivers(bases, (uint)(bases.Length * IntPtr.Size), out needed))
                    {
                        return [];
                    }
                }
                List<string> names = [];
                var name = new System.Text.StringBuilder(260);
                for (int i = 0; i < needed / IntPtr.Size; i++)
                {
                    name.Clear();
                    if (GetDeviceDriverBaseNameW(bases[i], name, (uint)name.Capacity) > 0)
                    {
                        names.Add(name.ToString());
                    }
                }
                return names;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return [];
            }
        }

        [DllImport("psapi.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDeviceDrivers([Out] IntPtr[] imageBases, uint size, out uint needed);

        [DllImport("psapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint GetDeviceDriverBaseNameW(IntPtr imageBase, System.Text.StringBuilder name, uint size);

        /// <summary>When listening started; null when not listening.</summary>
        public DateTime? ListeningSince { get; private set; }

        public string? Error { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (!Available || !WindowsManagesUsbC)
            {
                return Task.CompletedTask;
            }

            try
            {
                // A session left behind by a TBT5Star that crashed has the same name: the constructor replaces it.
                _session = new TraceEventSession(SessionName) { StopOnDispose = true };
                Collect(_session.Source, State, OnEvent);
                _session.EnableProvider(ClassExtensionProvider, TraceEventLevel.Verbose, ulong.MaxValue);
                _session.EnableProvider(PolicyManagerProvider, TraceEventLevel.Verbose, ulong.MaxValue);
                ListeningSince = DateTime.Now;
                TraceEventSession session = _session;
                _thread = new Thread(() =>
                {
                    try
                    {
                        session.Source.Process();
                    }
                    catch (Exception e)
                    {
                        logger.LogWarning(e, "The USB-C power trace session stopped");
                        Error = e.Message;
                        ListeningSince = null;
                    }
                }) { IsBackground = true, Name = "USB-C power events" };
                _thread.Start();
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Could not listen to the USB Connector Manager's trace events");
                Error = e.Message;
                _session?.Dispose();
                _session = null;
            }
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Dispose();
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            TraceEventSession? session = Interlocked.Exchange(ref _session, null);
            session?.Dispose();
            _thread?.Join(TimeSpan.FromSeconds(2));
            ListeningSince = null;
        }

        private void OnEvent()
        {
            // Plugging in a charger sends a burst of events: tell the pages at most once a second.
            DateTime now = DateTime.UtcNow;
            if (now - _lastPublish > TimeSpan.FromSeconds(1))
            {
                _lastPublish = now;
                live.Publish("power", "{}");
            }
        }

        /// <summary>The state described by a saved trace (.etl) of the same providers, e.g. one recorded with logman.</summary>
        public static UsbCPowerState ReadTraceFile(string etlPath)
        {
            var state = new UsbCPowerState();
            using var source = new ETWTraceEventSource(etlPath);
            Collect(source, state, null);
            source.Process();
            return state;
        }

        private static void Collect(TraceEventDispatcher source, UsbCPowerState state, Action? changed)
        {
            source.Dynamic.All += e =>
            {
                if (e.ProviderGuid != ClassExtensionProvider && e.ProviderGuid != PolicyManagerProvider)
                {
                    return;
                }
                var fields = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < e.PayloadNames.Length; i++)
                {
                    fields[e.PayloadNames[i]] = e.PayloadValue(i);
                }
                state.Apply(e.EventName, fields, e.TimeStamp);
                changed?.Invoke();
            };
        }
    }
}
