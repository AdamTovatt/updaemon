using Updaemon.Configuration;
using Updaemon.Models;

namespace Updaemon.Services
{
    /// <summary>
    /// systemctl for the scope's manager: the system's, or the user's own (<c>systemctl --user</c>).
    /// </summary>
    internal sealed class Systemctl
    {
        private readonly UpdaemonScope _scope;

        public Systemctl(UpdaemonScope scope)
        {
            _scope = scope;
        }

        internal Func<ProcessInvocation, CancellationToken, Task<ProcessRunner.Result>> Process { get; init; } = ProcessRunner.RunAsync;

        public Task<ProcessRunner.Result> RunAsync(CancellationToken cancellationToken, params string[] verb) =>
            Process(Invocation(verb), cancellationToken);

        /// <exception cref="InvalidOperationException">It failed; the message says how.</exception>
        public async Task<ProcessRunner.Result> RunAndCheckAsync(CancellationToken cancellationToken, params string[] verb)
        {
            ProcessInvocation invocation = Invocation(verb);
            return ProcessRunner.Check(invocation, await Process(invocation, cancellationToken));
        }

        /// <summary>
        /// Whether systemd starts <paramref name="unit"/> by itself; null when it has no such unit. Throws
        /// when systemctl cannot tell, as without a reachable manager: reading that as disabled would skip
        /// a restart in silence.
        /// </summary>
        public async Task<bool?> IsEnabledAsync(string unit, CancellationToken cancellationToken) =>
            ReadIsEnabled(unit, await RunAsync(cancellationToken, "is-enabled", unit));

        /// <summary>Whether the unit runs, and its restarts. One systemd does not have is not active.</summary>
        public async Task<ServiceState> GetStateAsync(string unit, CancellationToken cancellationToken) =>
            ParseState((await RunAndCheckAsync(cancellationToken, "show", "--property=ActiveState,NRestarts", unit)).StdOut);

        /// <summary>Reads <c>systemctl is-enabled</c>, as <see cref="IsEnabledAsync"/> describes.</summary>
        internal static bool? ReadIsEnabled(string unit, ProcessRunner.Result result)
        {
            string state = result.StdOut.Trim();
            return state switch
            {
                "enabled" or "enabled-runtime" => true,
                "disabled" => false,
                // Newer systemd says so; older ones only print the error.
                "not-found" => null,
                "" when result.StdErr.Contains("No such file or directory", StringComparison.Ordinal) => null,
                _ => throw new InvalidOperationException($"'systemctl is-enabled {unit}' could not tell whether it is enabled: {$"{state} {result.StdErr}".Trim()}"),
            };
        }

        /// <summary>Reads the <c>KEY=value</c> lines of <c>systemctl show</c>.</summary>
        internal static ServiceState ParseState(string output)
        {
            Dictionary<string, string> properties = output
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .ToDictionary(parts => parts[0], parts => parts[1].Trim());

            return new ServiceState(
                properties.GetValueOrDefault("ActiveState") == "active",
                int.TryParse(properties.GetValueOrDefault("NRestarts"), out int restarts) ? restarts : 0);
        }

        private ProcessInvocation Invocation(string[] verb) => new ProcessInvocation("systemctl", [.. _scope.SystemdScopeArguments, .. verb]);
    }
}
