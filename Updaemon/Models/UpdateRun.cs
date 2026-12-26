using System.Text.Json.Serialization;

namespace Updaemon.Models
{
    /// <summary>What started an <c>update</c> run.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<UpdateStarter>))]
    public enum UpdateStarter
    {
        Person,
        Timer,
    }

    /// <summary>
    /// How the update timer's unit or plist runs updaemon: what the timer managers write and
    /// <c>update</c> reads, so the run is recorded as <see cref="UpdateStarter.Timer"/>'s.
    /// </summary>
    public static class TimerRun
    {
        public const string Option = "--timer";

        /// <summary>Makes <c>update</c> do nothing until the last run is one timer interval old.</summary>
        public const string IfDueOption = "--if-due";

        public static IReadOnlyList<string> Arguments { get; } = new[] { "update", Option };

        /// <summary><see cref="Arguments"/> for a timer that also fires when no update is due.</summary>
        public static IReadOnlyList<string> IfDueArguments { get; } = [.. Arguments, IfDueOption];
    }

    /// <summary>One thing an update run could not update: an app, a plugin or updaemon itself, and why.</summary>
    public sealed record UpdateFailure(string Subject, string Reason);

    /// <summary>The last <c>update</c> run: when it started and finished, what started it, and what failed.</summary>
    /// <param name="StartedAt">Null in a record written before updaemon kept it.</param>
    public sealed record UpdateRun(DateTimeOffset? StartedAt, DateTimeOffset FinishedAt, UpdateStarter StartedBy, IReadOnlyList<UpdateFailure> Failures)
    {
        /// <summary>
        /// Whether the next run of a timer with this <paramref name="interval"/> is due. Counted from this run's
        /// start, as the timer counts, so a long run does not make the next one look early. A run in the future
        /// means the clock was set back; waiting for it could take forever, so the next one is due.
        /// </summary>
        public bool IsNextDue(TimeSpan interval, DateTimeOffset now)
        {
            TimeSpan elapsed = now - (StartedAt ?? FinishedAt);
            return elapsed < TimeSpan.Zero || elapsed >= interval - TimerInterval.Tolerance(interval);
        }

        /// <summary>This run without the failures of <paramref name="subjects"/>, once they were updated since.</summary>
        public UpdateRun WithoutFailuresOf(IEnumerable<string> subjects)
        {
            HashSet<string> fixedSubjects = subjects.ToHashSet();
            return this with { Failures = Failures.Where(failure => !fixedSubjects.Contains(failure.Subject)).ToList() };
        }
    }
}
