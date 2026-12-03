namespace TBT5Star.Tests
{
    /// <summary>DeviceLog.cs: <see cref="DeviceProblems"/>.</summary>
    public class DeviceLogTests
    {
        [Theory]
        [InlineData(10, "Device cannot start (code 10)")]
        [InlineData(22, "Disabled (code 22)")]
        [InlineData(28, "No driver installed (code 28)")]
        [InlineData(43, "Stopped after reporting problems: not recognized (code 43)")]
        [InlineData(52, "Driver signature could not be verified (code 52)")]
        public void Known_problem_codes_are_described(int code, string expected) =>
            Assert.Equal(expected, DeviceProblems.Describe(code));

        [Theory]
        [InlineData(0, "Problem code 0")]
        [InlineData(2, "Problem code 2")]
        [InlineData(999, "Problem code 999")]
        public void Other_codes_are_given_as_a_number(int code, string expected) =>
            Assert.Equal(expected, DeviceProblems.Describe(code));

        [Fact]
        public void Every_description_names_its_code()
        {
            for (int code = 1; code <= 60; code++)
            {
                Assert.Contains(code.ToString(System.Globalization.CultureInfo.InvariantCulture), DeviceProblems.Describe(code));
            }
        }
    }
}
