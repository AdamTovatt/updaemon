using System.Text.RegularExpressions;
using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Interfaces;
using Updaemon.IO;
using Updaemon.Models;

namespace Updaemon.Services
{
    /// <summary>
    /// Linux implementation of <see cref="ITimerManager"/> backed by a systemd timer and service
    /// unit in the scope's unit directory (system or user manager).
    /// </summary>
    public partial class LinuxTimerManager : ITimerManager
    {
        /// <summary>The unit's own record of the interval, as the timer fires more often; systemd ignores keys that start with X-.</summary>
        private const string IntervalKey = "X-UpdaemonInterval";

        private static readonly TimeSpan LongestCheckStep = TimeSpan.FromHours(1);

        private readonly UpdaemonScope _scope;
        private readonly Systemctl _systemctl;
        private readonly string _timerUnitName;
        private readonly string _timerUnitPath;
        private readonly string _serviceUnitPath;

        public LinuxTimerManager(UpdaemonScope scope)
            : this(scope, new Systemctl(scope))
        {
        }

        internal LinuxTimerManager(UpdaemonScope scope, Systemctl systemctl)
        {
            _scope = scope;
            _systemctl = systemctl;
            _timerUnitName = scope.TimerLabel + ".timer";
            _timerUnitPath = Path.Combine(scope.UnitDirectory, _timerUnitName);
            _serviceUnitPath = Path.Combine(scope.UnitDirectory, scope.TimerLabel + ".service");
        }

        /// <summary>
        /// Sets the timer or, when it cannot be started, puts back the previous one, or none where there was
        /// none: units left behind that systemd refuses would show in 'status' as a timer that is on.
        /// </summary>
        public async Task SetTimerAsync(TimeSpan interval, ReachableServiceManager reachable, CancellationToken cancellationToken = default)
        {
            TimerSnapshot previous = await CaptureAsync(cancellationToken);

            try
            {
                await WriteUnitsAsync(BuildTimerUnit(interval), BuildServiceUnit(_scope.UpdaemonCommandPath), cancellationToken);
                await _systemctl.RunAndCheckAsync(cancellationToken, "enable", _timerUnitName);
                // Not 'start', which does nothing to a timer that runs: a replaced one is to count from when it was set.
                await _systemctl.RunAndCheckAsync(cancellationToken, "restart", _timerUnitName);
            }
            catch (Exception failure)
            {
                try
                {
                    // Also when the run was cancelled, so not cancelled itself.
                    await RestoreAsync(previous, reachable, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"{failure.Message.TrimEnd('.')}. Putting back the update timer as it was failed too: {ex.Message}", failure);
                }

                if (failure is OperationCanceledException)
                {
                    throw;
                }

                throw new InvalidOperationException(
                    $"{failure.Message.TrimEnd('.')}. {(previous.TimerUnit == null ? "The update timer is off, as before." : "The update timer is back as it was.")}", failure);
            }
        }

        /// <summary>
        /// The units as they were before the timer is set, each null when there was none, and what systemd made
        /// of the timer: it enables and runs a unit independently of each other.
        /// </summary>
        private sealed record TimerSnapshot(string? TimerUnit, string? ServiceUnit, bool IsEnabled, bool IsActive);

        private async Task<TimerSnapshot> CaptureAsync(CancellationToken cancellationToken)
        {
            string? timerUnit = await ReadIfThereAsync(_timerUnitPath, cancellationToken);
            return new TimerSnapshot(
                timerUnit,
                await ReadIfThereAsync(_serviceUnitPath, cancellationToken),
                timerUnit != null && await IsTimerEnabledAsync(cancellationToken),
                timerUnit != null && (await _systemctl.GetStateAsync(_timerUnitName, cancellationToken)).IsActive);
        }

        /// <summary>
        /// A timer enabled only until the next boot comes back enabled for good. updaemon never enables one that
        /// way, and one that is on is meant to stay on.
        /// </summary>
        private async Task RestoreAsync(TimerSnapshot snapshot, ReachableServiceManager reachable, CancellationToken cancellationToken)
        {
            if (snapshot.TimerUnit == null)
            {
                await RemoveTimerAsync(reachable, cancellationToken);
                if (snapshot.ServiceUnit != null)
                {
                    await WriteUnitsAsync(timerUnit: null, snapshot.ServiceUnit, cancellationToken);
                }

                return;
            }

            await WriteUnitsAsync(snapshot.TimerUnit, snapshot.ServiceUnit, cancellationToken);
            await _systemctl.RunAndCheckAsync(cancellationToken, snapshot.IsEnabled ? "enable" : "disable", _timerUnitName);
            await _systemctl.RunAndCheckAsync(cancellationToken, snapshot.IsActive ? "restart" : "stop", _timerUnitName);
        }

        private async Task WriteUnitsAsync(string? timerUnit, string? serviceUnit, CancellationToken cancellationToken)
        {
            await WriteOrDeleteAsync(_serviceUnitPath, serviceUnit, cancellationToken);
            await WriteOrDeleteAsync(_timerUnitPath, timerUnit, cancellationToken);
            await _systemctl.RunAndCheckAsync(cancellationToken, "daemon-reload");
        }

        private static async Task WriteOrDeleteAsync(string path, string? unit, CancellationToken cancellationToken)
        {
            if (unit == null)
            {
                File.Delete(path);
            }
            else
            {
                await AtomicFile.WriteAsync(path, unit, AtomicFile.Readable, cancellationToken);
            }
        }

        private static async Task<string?> ReadIfThereAsync(string path, CancellationToken cancellationToken) =>
            File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken) : null;

        public async Task RemoveTimerAsync(ReachableServiceManager reachable, CancellationToken cancellationToken = default)
        {
            // Either fails for a timer that does not exist, which is fine; not for one that then still runs or is enabled.
            ProcessRunner.Result stop = await _systemctl.RunAsync(cancellationToken, "stop", _timerUnitName);
            if (!stop.Success && (await _systemctl.GetStateAsync(_timerUnitName, cancellationToken)).IsActive)
            {
                throw new InvalidOperationException($"The update timer could not be stopped: {stop.StdErr.Trim()}");
            }

            ProcessRunner.Result disable = await _systemctl.RunAsync(cancellationToken, "disable", _timerUnitName);
            if (!disable.Success && await IsTimerEnabledAsync(cancellationToken))
            {
                throw new InvalidOperationException($"The update timer could not be disabled: {disable.StdErr.Trim()}");
            }

            await WriteUnitsAsync(timerUnit: null, serviceUnit: null, cancellationToken);
        }

        /// <summary>A timer never set has no unit, so is not enabled.</summary>
        public async Task<bool> IsTimerEnabledAsync(CancellationToken cancellationToken = default)
        {
            return await _systemctl.IsEnabledAsync(_timerUnitName, cancellationToken) ?? false;
        }

        public async Task<TimeSpan?> GetCurrentIntervalAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                return await ReadIfThereAsync(_timerUnitPath, cancellationToken) is string unit ? ReadInterval(unit) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public async Task<ZeroXTimer?> FindZeroXTimerAsync(CancellationToken cancellationToken = default)
        {
            if (!_scope.IsSystem || !File.Exists(_timerUnitPath))
            {
                return null;
            }

            bool enabled = await IsTimerEnabledAsync(cancellationToken);
            string? serviceUnit = await ReadIfThereAsync(_serviceUnitPath, cancellationToken);
            return ZeroXTimerFrom(enabled, await File.ReadAllTextAsync(_timerUnitPath, cancellationToken), serviceUnit);
        }

        /// <summary>
        /// 0.x's timer units have the system scope's names. One turned off was left behind, disabled, by
        /// 0.x's 'timer -', where this updaemon deletes them: it is found as off, to be removed. One that
        /// is on runs 'update' without <see cref="TimerRun.Option"/>, so its runs
        /// would read as started by hand: it is found as on, to be rewritten in place with its interval.
        /// One whose interval cannot be read is left as it is rather than turned off.
        /// </summary>
        internal ZeroXTimer? ZeroXTimerFrom(bool enabled, string timerUnit, string? serviceUnit)
        {
            string[] files = serviceUnit == null ? [_timerUnitPath] : [_timerUnitPath, _serviceUnitPath];
            if (!enabled)
            {
                return new ZeroXTimer(files, IsOn: false, Interval: null);
            }

            bool isOwn = serviceUnit?.Contains($" {string.Join(' ', TimerRun.Arguments)}", StringComparison.Ordinal) ?? false;
            if (isOwn || ReadInterval(timerUnit) is not TimeSpan interval)
            {
                return null;
            }

            return new ZeroXTimer(files, IsOn: true, interval);
        }

        /// <summary>
        /// A timer that is on was rewritten in place by <see cref="SetTimerAsync"/>, under the same names,
        /// so there is nothing left to remove.
        /// </summary>
        public Task RemoveZeroXTimerAsync(ZeroXTimer timer, ReachableServiceManager reachable, CancellationToken cancellationToken = default)
        {
            return timer.IsOn ? Task.CompletedTask : RemoveTimerAsync(reachable, cancellationToken);
        }

        /// <summary>
        /// The interval of a timer unit <see cref="BuildTimerUnit"/> wrote, or of one with the
        /// <c>OnCalendar=</c> line earlier versions wrote, or null.
        /// </summary>
        internal static TimeSpan? ReadInterval(string timerUnit)
        {
            Match interval = IntervalLine().Match(timerUnit);
            if (interval.Success)
            {
                return TimerInterval.Parse(interval.Groups[1].Value);
            }

            Match match = CalendarLine().Match(timerUnit);
            if (!match.Success)
            {
                return null;
            }

            Group seconds = match.Groups["s"], minutes = match.Groups["m"], hours = match.Groups["h"];
            return seconds.Success ? TimeSpan.FromSeconds(int.Parse(seconds.Value))
                : minutes.Success ? TimeSpan.FromMinutes(int.Parse(minutes.Value))
                : TimeSpan.FromHours(int.Parse(hours.Value));
        }

        [GeneratedRegex("^" + IntervalKey + "=(.+)$", RegexOptions.Multiline)]
        private static partial Regex IntervalLine();

        [GeneratedRegex(@"^OnCalendar=(?:\*:\*:0/(?<s>\d{1,9})|\*:0/(?<m>\d{1,9}):00|0/(?<h>\d{1,9}):00:00)$", RegexOptions.Multiline)]
        private static partial Regex CalendarLine();

        internal static string BuildServiceUnit(string updaemonPath)
        {
            return $"""
                [Unit]
                Description=Updaemon update service

                [Service]
                Type=oneshot
                ExecStart={SystemdSyntax.QuoteArgument(updaemonPath)} {string.Join(' ', TimerRun.IfDueArguments)}

                """;
        }

        /// <summary>
        /// Fires 5 minutes after the timer starts, at boot or when it is set, and then every check step after the
        /// service last started. Whether an update is due then is <see cref="TimerRun.IfDueOption"/>'s to tell.
        /// There is no OnBootSec=: systemd fires that at once when the timer starts later than it.
        /// </summary>
        internal static string BuildTimerUnit(TimeSpan interval)
        {
            (TimeSpan step, TimeSpan accuracy) = CheckSchedule(interval);
            return $"""
                [Unit]
                Description=Run updaemon update periodically

                [Timer]
                OnActiveSec=5m
                OnUnitActiveSec={TimerInterval.Format(step)}
                AccuracySec={Math.Ceiling(accuracy.TotalMilliseconds)}ms
                {IntervalKey}={TimerInterval.Format(interval)}

                [Install]
                WantedBy=timers.target

                """;
        }

        /// <summary>
        /// How often the timer checks, and how late it may be. The step is the interval in equal parts of at
        /// most <see cref="LongestCheckStep"/>: a run that finds nothing due counts as the service's last start
        /// too, so it can put an update off by a step, which must not be a day.
        /// </summary>
        private static (TimeSpan Step, TimeSpan Accuracy) CheckSchedule(TimeSpan interval)
        {
            double steps = Math.Ceiling(interval / LongestCheckStep);
            return (
                // Rounded up to whole seconds, so that the last step is never short of the interval.
                TimeSpan.FromSeconds(Math.Ceiling(interval.TotalSeconds / steps)),
                // Over all steps together, half the tolerance. The other half is for how long updaemon takes to start.
                TimerInterval.Tolerance(interval) / 2 / steps);
        }
    }
}
