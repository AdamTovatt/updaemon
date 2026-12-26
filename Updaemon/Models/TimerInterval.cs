namespace Updaemon.Models
{
    /// <summary>The update timer's interval as people write and read it: <c>30s</c>, <c>5m</c>, <c>1h</c>, <c>1d</c>.</summary>
    public static class TimerInterval
    {
        /// <summary>The interval <paramref name="interval"/> names, or null when it is not a positive whole number of s, m, h or d, or is longer than a <see cref="TimeSpan"/> holds.</summary>
        public static TimeSpan? Parse(string interval)
        {
            interval = interval.Trim().ToLowerInvariant();
            if (interval.Length < 2 || !int.TryParse(interval[..^1], out int value) || value <= 0)
            {
                return null;
            }

            long? unitSeconds = interval[^1] switch
            {
                's' => 1,
                'm' => 60,
                'h' => 3600,
                'd' => 86400,
                _ => null,
            };
            return value * unitSeconds is long seconds && seconds <= TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond
                ? TimeSpan.FromSeconds(seconds)
                : null;
        }

        /// <summary>In the largest unit that names it exactly.</summary>
        public static string Format(TimeSpan interval)
        {
            long seconds = (long)interval.TotalSeconds;
            return seconds % 86400 == 0 ? $"{seconds / 86400}d"
                : seconds % 3600 == 0 ? $"{seconds / 3600}h"
                : seconds % 60 == 0 ? $"{seconds / 60}m"
                : $"{seconds}s";
        }

        /// <summary>
        /// How much less than <paramref name="interval"/> may lie between two runs the timer started one
        /// interval apart: a tenth of it, at most a minute.
        /// </summary>
        public static TimeSpan Tolerance(TimeSpan interval)
        {
            TimeSpan tenth = interval / 10;
            return tenth < TimeSpan.FromMinutes(1) ? tenth : TimeSpan.FromMinutes(1);
        }
    }
}
