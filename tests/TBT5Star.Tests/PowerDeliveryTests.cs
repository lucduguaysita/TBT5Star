namespace TBT5Star.Tests
{
    /// <summary>PowerDelivery.cs: decoding power data objects and folding the USB Connector Manager's events.</summary>
    public class PowerDeliveryTests
    {
        private static readonly DateTime T0 = new(2026, 12, 6, 12, 0, 0);

        // Fixed PDO: volts in 50 mV units at 19:10, amps in 10 mA units at 9:0.
        private static uint Fixed(double volts, double amps, uint flags = 0) =>
            flags | ((uint)Math.Round(volts / 0.05) << 10) | (uint)Math.Round(amps / 0.01);

        // SPR PPS: type 3, subtype 0; max V 24:17 and min V 15:8 in 100 mV, max I 6:0 in 50 mA.
        private static uint Pps(double minV, double maxV, double amps) =>
            (3u << 30) | ((uint)Math.Round(maxV / 0.1) << 17) | ((uint)Math.Round(minV / 0.1) << 8) | (uint)Math.Round(amps / 0.05);

        private static Dictionary<string, object?> Fields(params (string Name, object? Value)[] fields) =>
            fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.OrdinalIgnoreCase);

        [Fact]
        public void A_fixed_pdo_gives_voltage_current_and_power()
        {
            var pdo = new PowerDataObject(Fixed(20, 3.25));
            Assert.Equal("fixed", pdo.Kind);
            Assert.Equal(20, pdo.MaxVolts, 3);
            Assert.Equal(3.25, pdo.MaxAmps!.Value, 3);
            Assert.Equal(65, pdo.MaxWatts, 3);
            Assert.Equal("20 V · 3.25 A (65 W)", pdo.Text);
            Assert.False(pdo.IsEpr);
        }

        [Fact]
        public void A_28_volt_fixed_pdo_is_epr() => Assert.True(new PowerDataObject(Fixed(28, 5)).IsEpr);

        [Fact]
        public void A_pps_pdo_gives_its_voltage_range()
        {
            var pdo = new PowerDataObject(Pps(3.3, 21, 3));
            Assert.Equal("PPS", pdo.Kind);
            Assert.Equal("PPS 3.3–21 V · 3 A (63 W)", pdo.Text);
        }

        [Fact]
        public void The_first_pdo_flags_are_named()
        {
            uint flags = (1u << 29) | (1u << 26) | (1u << 23);
            Assert.Equal(["dual-role power", "USB data", "EPR capable"], new PowerDataObject(Fixed(5, 3, flags)).FirstPdoFlags);
        }

        [Fact]
        public void Pdos_are_read_from_an_array_and_cut_to_the_count()
        {
            var fields = Fields(("PdoCount", 2), ("PDOs", new object[] { (int)Fixed(5, 3), (int)Fixed(20, 5), 0, 0, 0, 0, 0 }));
            IReadOnlyList<PowerDataObject> pdos = UsbCPowerState.Pdos(fields);
            Assert.Equal(2, pdos.Count);
            Assert.Equal(100, pdos[1].MaxWatts, 3);
        }

        [Fact]
        public void Pdos_are_read_from_bytes()
        {
            byte[] bytes = [.. BitConverter.GetBytes(Fixed(5, 3)), .. BitConverter.GetBytes(Fixed(15, 3))];
            IReadOnlyList<PowerDataObject> pdos = UsbCPowerState.Pdos(Fields(("PdoCount", 2), ("PDOs", bytes)));
            Assert.Equal([5.0, 15.0], pdos.Select(p => Math.Round(p.MaxVolts, 2)));
        }

        [Fact]
        public void Attaching_a_charger_builds_up_the_connector()
        {
            var state = new UsbCPowerState();
            state.Apply("UcmConnectorTypeCAttach", Fields(("ConnectorId", 1L), ("PortPartnerType", 1), ("CurrentAdvertisement", 3), ("ChargingState", 2)), T0);
            state.Apply("UcmConnectorPdPartnerSourceCaps", Fields(("ConnectorId", 1L), ("PdoCount", 2), ("PDOs", new object[] { (int)Fixed(5, 3), (int)Fixed(20, 3.25) })), T0);
            state.Apply("UcmConnectorPdConnectionStateChangedInternal", Fields(("ConnectorId", 1L), ("PdConnState", 3), ("ChargingState", 2)), T0);
            state.Apply("UcmConnectorPowerDirectionChanged", Fields(("ConnectorId", 1L), ("Success", true), ("PowerRoleChangedFrom", 2), ("PowerRoleChangedTo", 1)), T0);
            state.Apply("CadUpdate", Fields(("PortId", 1L), ("SourceId", 0L), ("PortType", 1), ("Flags", 0), ("MaxCurrent", 3250), ("Voltage", 20000)), T0);

            UsbCConnector c = Assert.Single(state.Connectors);
            Assert.True(c.Attached);
            Assert.Equal("a host, charger or dock", c.PartnerText);
            Assert.Equal("contract negotiated", c.PdText);
            Assert.Equal("charging normally", c.ChargingText);
            Assert.Equal("this PC takes power (sink)", c.PowerRoleText);
            Assert.Equal(65, c.PartnerMaxWatts!.Value, 3);
            Assert.Equal("20 V · 3.25 A (65 W)", c.Charge!.Text);
            Assert.Contains(("Contract", "20 V · 3.25 A (65 W)"), c.Facts);
            Assert.Empty(state.OtherChargeInputs);
            Assert.Equal(5, state.Events.Count);
            Assert.Equal("CadUpdate", state.Events[0].Name);   // newest first
        }

        [Fact]
        public void Detaching_clears_the_partner_but_keeps_the_port()
        {
            var state = new UsbCPowerState();
            state.Apply("UcmConnectorCreate", Fields(("ConnectorId", 2L), ("IsPdSupported", true)), T0);
            state.Apply("UcmConnectorTypeCAttach", Fields(("ConnectorId", 2L), ("PortPartnerType", 0), ("ChargingState", 3)), T0);
            state.Apply("UcmConnectorTypeCDetach", Fields(("ConnectorId", 2L)), T0.AddSeconds(5));

            UsbCConnector c = Assert.Single(state.Connectors);
            Assert.False(c.Attached);
            Assert.True(c.PdSupported);
            Assert.Null(c.ChargingState);
            Assert.Equal("nothing connected", c.AttachText);
        }

        [Fact]
        public void Slow_charging_needs_attention()
        {
            var state = new UsbCPowerState();
            state.Apply("UcmConnectorChargingStateChanged", Fields(("ConnectorId", 1L), ("ChargingState", 3)), T0);
            Assert.True(Assert.Single(state.Connectors).ChargingNeedsAttention);
        }

        [Fact]
        public void Alternate_modes_are_tracked()
        {
            var state = new UsbCPowerState();
            state.Apply("UcmConnectorAlternateModeEntered", Fields(("ConnectorId", 1L), ("SVID", 0xFF01), ("Mode", 1)), T0);
            state.Apply("UcmConnectorAlternateModeEntered", Fields(("ConnectorId", 1L), ("SVID", 0x8087), ("Mode", 1)), T0);
            state.Apply("UcmConnectorAlternateModeExited", Fields(("ConnectorId", 1L), ("SVID", 0x8087), ("Mode", 1)), T0);
            Assert.Equal(["DisplayPort (mode 1)"], Assert.Single(state.Connectors).AltModeTexts);
        }

        [Fact]
        public void A_charge_input_with_an_unknown_port_is_listed_apart()
        {
            var state = new UsbCPowerState();
            state.Apply("CadUpdate", Fields(("PortId", 7L), ("MaxCurrent", 3000), ("Voltage", 5000)), T0);
            Assert.Empty(state.Connectors);
            Assert.Equal("5 V · 3 A (15 W)", Assert.Single(state.OtherChargeInputs).Text);
        }

        [Fact]
        public void A_charge_input_without_power_reads_none() =>
            Assert.Equal("none", new ChargeInput(1, 0, 0, 0, 0, 0, T0).Text);

        [Fact]
        public void Events_without_a_connector_are_kept_but_not_folded()
        {
            var state = new UsbCPowerState();
            Assert.False(state.Apply("DriverLoad", Fields(("Status", 0)), T0));
            Assert.Empty(state.Connectors);
            Assert.Single(state.Events);
        }

        [Fact]
        public void The_loaded_drivers_can_be_listed() =>
            Assert.Contains("ntoskrnl.exe", PowerDeliveryMonitor.LoadedDrivers(), StringComparer.OrdinalIgnoreCase);

        [Theory]
        [InlineData(true, true, true, false, 45200, "On external power · battery 50%, charging at 45.2 W")]
        [InlineData(false, true, false, true, -12000, "On battery · battery 50%, using 12 W")]
        [InlineData(true, false, false, false, 0, "On external power (no battery)")]
        public void Battery_text(bool ac, bool present, bool charging, bool discharging, int rate, string expected) =>
            Assert.Equal(expected, new BatteryState(ac, present, charging, discharging, rate, 25000, 50000).Text);
    }
}
