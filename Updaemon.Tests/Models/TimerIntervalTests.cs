using Updaemon.Models;

namespace Updaemon.Tests.Models
{
    public class TimerIntervalTests
    {
        [Theory]
        [InlineData(30, "30s")]
        [InlineData(45, "45s")]
        [InlineData(90, "90s")]
        [InlineData(300, "5m")]
        [InlineData(3600, "1h")]
        [InlineData(7200, "2h")]
        [InlineData(25200, "7h")]
        [InlineData(86400, "1d")]
        [InlineData(90000, "25h")]
        public void Format_UsesTheLargestUnitThatNamesItExactly(int seconds, string expected)
        {
            Assert.Equal(expected, TimerInterval.Format(TimeSpan.FromSeconds(seconds)));
        }

        [Theory]
        [InlineData("30s", 30)]
        [InlineData(" 5M ", 300)]
        [InlineData("2h", 7200)]
        [InlineData("0h", null)]
        [InlineData("-1m", null)]
        [InlineData("1d", 86400)]
        [InlineData("24h", 86400)]
        [InlineData("0d", null)]
        [InlineData("5w", null)]
        [InlineData("h", null)]
        [InlineData("", null)]
        public void Parse_ReadsAPositiveWholeNumberOfSecondsMinutesHoursOrDays(string interval, int? expectedSeconds)
        {
            Assert.Equal(expectedSeconds == null ? null : TimeSpan.FromSeconds(expectedSeconds.Value), TimerInterval.Parse(interval));
        }

        [Theory]
        [InlineData("10675199d", true)]
        [InlineData("10675200d", false)]
        [InlineData("2147483647h", false)]
        [InlineData("2147483647m", true)]
        public void Parse_LongerThanATimeSpanHolds_IsNone(string interval, bool fits)
        {
            Assert.Equal(fits, TimerInterval.Parse(interval) != null);
        }

        [Theory]
        [InlineData(30, 3000)]
        [InlineData(300, 30_000)]
        [InlineData(600, 60_000)]
        [InlineData(86400, 60_000)]
        public void Tolerance_IsATenthUpToAMinute(int seconds, int expectedMilliseconds)
        {
            Assert.Equal(TimeSpan.FromMilliseconds(expectedMilliseconds), TimerInterval.Tolerance(TimeSpan.FromSeconds(seconds)));
        }
    }
}
