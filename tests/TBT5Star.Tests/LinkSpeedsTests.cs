namespace TBT5Star.Tests
{
    public class LinkSpeedsTests
    {
        private static readonly LinkSpeed Slow = new(100, "slow");
        private static readonly LinkSpeed Fast = new(200, "fast");

        [Fact]
        public void Min_of_two_nulls_is_null() => Assert.Null(LinkSpeed.Min(null, null));

        [Fact]
        public void Min_ignores_an_unknown_side()
        {
            Assert.Same(Slow, LinkSpeed.Min(Slow, null));
            Assert.Same(Fast, LinkSpeed.Min(null, Fast));
        }

        [Fact]
        public void Min_picks_the_slower_link_and_the_first_on_a_tie()
        {
            Assert.Same(Slow, LinkSpeed.Min(Slow, Fast));
            Assert.Same(Slow, LinkSpeed.Min(Fast, Slow));
            LinkSpeed same = new(100, "same speed");
            Assert.Same(Slow, LinkSpeed.Min(Slow, same));
        }

        [Fact]
        public void SpeedTier_of_an_unknown_link_is_unknown() => Assert.Equal("unknown", LinkSpeeds.SpeedTier(null));

        [Theory]
        [InlineData(0, "0")]
        [InlineData(1.5e6, "0")]       // USB 1.x Low Speed
        [InlineData(12e6, "0")]        // USB 1.x Full Speed: upper bound is inclusive
        [InlineData(12.1e6, "0")]      // within the 1% tolerance
        [InlineData(12.2e6, "1")]
        [InlineData(480e6, "1")]       // USB 2.0
        [InlineData(484e6, "1")]
        [InlineData(485e6, "2")]
        [InlineData(5e9, "2")]         // USB 3.2 Gen 1
        [InlineData(5.04e9, "2")]
        [InlineData(5.06e9, "3")]
        [InlineData(7.877e9, "3")]     // PCIe 3.0 ×1 is a bit under 8 Gbit/s
        [InlineData(10e9, "3")]        // USB 3.2 Gen 2
        [InlineData(10.2e9, "4")]
        [InlineData(20e9, "4")]        // USB 3.2 Gen 2x2, USB4 20
        [InlineData(20.3e9, "5")]
        [InlineData(32e9, "5")]        // PCIe tunnel over a 40 Gbit/s USB4 link
        [InlineData(80e9, "5")]
        [InlineData(1e12, "5")]
        public void SpeedTier_buckets_links_by_their_upper_bound(double bits, string expected) =>
            Assert.Equal(expected, LinkSpeeds.SpeedTier(bits));

        [Theory]
        [InlineData(UsbGeneration.Usb1, 12e6, "0")]
        [InlineData(UsbGeneration.Usb2, 480e6, "1")]
        [InlineData(UsbGeneration.Usb3, 5e9, "2")]
        [InlineData(UsbGeneration.Usb4, 40e9, "5")]
        public void GenerationBits_gives_each_generation_its_own_tier(UsbGeneration generation, double bits, string tier)
        {
            Assert.Equal(bits, LinkSpeeds.GenerationBits(generation));
            Assert.Equal(tier, LinkSpeeds.SpeedTier(LinkSpeeds.GenerationBits(generation)));
        }

        [Fact]
        public void TunnelOver_is_80_percent_of_the_usb4_link()
        {
            LinkSpeed usb4 = TestData.Gbps(40, "USB4 40 Gbit/s (2 × 20)");
            LinkSpeed tunnel = LinkSpeeds.TunnelOver(usb4);
            Assert.Equal(32e9 / 8, tunnel.BytesPerSecond, 1e-3);
            Assert.Equal("PCIe tunnel over USB4 40 Gbit/s (2 × 20)", tunnel.Label);
        }

        [Theory]
        [InlineData(0, "0.00 B/s")]
        [InlineData(999, "999 B/s")]
        [InlineData(125e3, "125 KB/s")]
        [InlineData(1.5e6, "1.50 MB/s")]          // USB 1.x Full Speed, 12 Mbit/s
        [InlineData(60e6, "60.0 MB/s")]           // USB 2.0, 480 Mbit/s
        [InlineData(625e6, "625 MB/s")]           // USB 3.2 Gen 1
        [InlineData(1.25e9, "1.25 GB/s")]         // USB 3.2 Gen 2
        [InlineData(4e9, "4.00 GB/s")]            // PCIe tunnel over USB4 40
        [InlineData(2e12, "2000 GB/s")]           // GB/s is the largest unit
        public void Format_picks_a_unit_and_three_significant_digits(double bytesPerSecond, string expected)
        {
            // Formatted with the invariant culture whatever the machine's: check it under a comma-decimal one too.
            using (TestData.InvariantCulture())
            {
                Assert.Equal(expected, LinkSpeeds.Format(new LinkSpeed(bytesPerSecond, "x")));
            }

            System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fr-CA");
                Assert.Equal(expected, LinkSpeeds.Format(new LinkSpeed(bytesPerSecond, "x")));
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }

        [Theory]
        [InlineData(0u, 4u)]
        [InlineData(7u, 4u)]
        [InlineData(4u, 0u)]
        [InlineData(4u, 33u)]
        public void ForPci_rejects_unknown_speed_codes_and_widths(uint speedCode, uint width) =>
            Assert.Null(LinkSpeeds.ForPci(speedCode, width));

        [Theory]
        [InlineData(1u, 1u, 2.5e9 * 0.8, "PCIe 1.0 ×1")]
        [InlineData(2u, 1u, 5e9 * 0.8, "PCIe 2.0 ×1")]
        [InlineData(3u, 4u, 4 * 8e9 * 128 / 130, "PCIe 3.0 ×4")]
        [InlineData(4u, 4u, 4 * 16e9 * 128 / 130, "PCIe 4.0 ×4")]
        [InlineData(5u, 32u, 32 * 32e9 * 128 / 130, "PCIe 5.0 ×32")]
        [InlineData(6u, 16u, 16 * 64e9 * 242 / 256, "PCIe 6.0 ×16")]
        public void ForPci_accounts_for_transfer_rate_lanes_and_encoding(uint speedCode, uint width, double bits, string label)
        {
            LinkSpeed link = LinkSpeeds.ForPci(speedCode, width)!;
            Assert.Equal(bits / 8, link.BytesPerSecond, bits / 8 * 1e-12);
            Assert.Equal(label, link.Label);
        }

        [Theory]
        [InlineData("Thunderbolt(TM) Controller - 15EF", 40, "Thunderbolt (40 Gbit/s)")]
        [InlineData("USB4 Router (1.0)", 40, "USB4 (40 Gbit/s)")]
        [InlineData("USB4(TM) Device Router (1.0)", 40, "USB4 (40 Gbit/s)")]
        [InlineData("USB4 Router (2.0)", 80, "USB4 v2 (80 Gbit/s)")]
        public void ForUsb4Router_reads_the_usb4_version_from_the_name(string name, double gbps, string label)
        {
            LinkSpeed link = LinkSpeeds.ForUsb4Router(name)!;
            Assert.Equal(gbps * 1e9 / 8, link.BytesPerSecond);
            Assert.Equal(label, link.Label);
        }

        [Theory]
        [InlineData("USB4 Device Router")]
        [InlineData("CalDigit TS5 Plus")]
        [InlineData("")]
        public void ForUsb4Router_without_a_version_is_unknown(string name) =>
            Assert.Null(LinkSpeeds.ForUsb4Router(name));

        [Theory]
        [InlineData(0x8u, 10)]
        [InlineData(0x4u, 20)]
        [InlineData(0x2u, 40)]
        [InlineData(0x0u, 0)]
        [InlineData(0x1u, 0)]
        [InlineData(0x6u, 0)]   // a mask, not a single speed
        [InlineData(0x10u, 0)]
        public void Usb4LaneGbps_decodes_one_speed_code(uint code, int expected) =>
            Assert.Equal(expected, LinkSpeeds.Usb4LaneGbps(code));

        [Theory]
        [InlineData(0xEu, 40)]
        [InlineData(0x6u, 40)]
        [InlineData(0xCu, 20)]
        [InlineData(0x4u, 20)]
        [InlineData(0x8u, 10)]
        [InlineData(0x0u, 0)]
        [InlineData(0x1u, 0)]
        public void Usb4FastestLaneGbps_picks_the_fastest_bit_of_the_mask(uint mask, int expected) =>
            Assert.Equal(expected, LinkSpeeds.Usb4FastestLaneGbps(mask));

        [Theory]
        [InlineData(0x0u, 0x2u)]   // speed unknown
        [InlineData(0x1u, 0x2u)]
        [InlineData(0x4u, 0x0u)]   // width unknown
        public void ForUsb4Link_needs_both_speed_and_width(uint speed, uint width) =>
            Assert.Null(LinkSpeeds.ForUsb4Link(speed, width, null));

        [Theory]
        [InlineData(0x8u, 0x1u, 10, "USB4 10 Gbit/s (1 × 10)")]
        [InlineData(0x8u, 0x2u, 20, "USB4 20 Gbit/s (2 × 10)")]
        [InlineData(0x4u, 0x1u, 20, "USB4 20 Gbit/s (1 × 20)")]
        [InlineData(0x4u, 0x2u, 40, "USB4 40 Gbit/s (2 × 20)")]
        [InlineData(0x2u, 0x2u, 80, "USB4 80 Gbit/s (2 × 40)")]
        [InlineData(0x2u, 0x4u, 120, "USB4 asymmetric (120 / 40 Gbit/s)")]
        [InlineData(0x2u, 0x8u, 120, "USB4 asymmetric (120 / 40 Gbit/s)")]
        public void ForUsb4Link_multiplies_lane_speed_by_lanes(uint speed, uint width, double gbps, string label)
        {
            LinkSpeed link = LinkSpeeds.ForUsb4Link(speed, width, null)!;
            Assert.Equal(gbps * 1e9 / 8, link.BytesPerSecond);
            Assert.Equal(label, link.Label);
        }

        [Fact]
        public void ForUsb4Link_mentions_a_faster_device_maximum()
        {
            LinkSpeed link = LinkSpeeds.ForUsb4Link(0x4, 0x2, TestData.Gbps(80, "USB4 v2 (80 Gbit/s)"))!;
            Assert.Equal("USB4 40 Gbit/s (2 × 20), device supports 80 Gbit/s", link.Label);
            Assert.Equal(40e9 / 8, link.BytesPerSecond);
        }

        [Theory]
        [InlineData(40)]   // the same as the link
        [InlineData(20)]   // slower than the link: nothing to point out
        public void ForUsb4Link_does_not_mention_a_device_maximum_it_reaches(double deviceGbps)
        {
            LinkSpeed link = LinkSpeeds.ForUsb4Link(0x4, 0x2, TestData.Gbps(deviceGbps, "max"))!;
            Assert.Equal("USB4 40 Gbit/s (2 × 20)", link.Label);
        }

        [Fact]
        public void ForUsb4Link_and_ForUsb4Router_agree_on_a_full_speed_usb4_v1_link()
        {
            LinkSpeed router = LinkSpeeds.ForUsb4Router("USB4 Router (1.0)")!;
            LinkSpeed link = LinkSpeeds.ForUsb4Link(0x4, 0x2, router)!;
            Assert.Equal(router.BytesPerSecond, link.BytesPerSecond);
            Assert.DoesNotContain("device supports", link.Label);
        }
    }
}
