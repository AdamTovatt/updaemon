using Updaemon.Configuration;
using Updaemon.Services;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// Answers systemctl for the scope's timer unit as systemd would, and refuses to start the timer while
    /// its unit holds <see cref="Refused"/>.
    /// </summary>
    internal sealed class FakeSystemctl
    {
        private readonly UpdaemonScope _scope;
        private readonly string _timerUnitPath;

        /// <summary>What a daemon-reload last read, not what is on disk.</summary>
        private string? _loaded;

        public FakeSystemctl(UpdaemonScope scope, string timerUnitPath)
        {
            _scope = scope;
            _timerUnitPath = timerUnitPath;
        }

        public bool IsEnabled { get; set; }

        /// <summary>The unit the timer runs with; null while it is stopped.</summary>
        public string? Running { get; set; }

        public string? Refused { get; set; }

        /// <summary>Verbs that fail the next time, changing nothing.</summary>
        public HashSet<string> FailOnce { get; } = new HashSet<string>();

        /// <summary>Run before each verb is answered.</summary>
        public Action<string>? OnVerb { get; set; }

        public Task<ProcessRunner.Result> RunAsync(ProcessInvocation invocation, CancellationToken cancellationToken)
        {
            Assert.Equal("systemctl", invocation.Command);
            Assert.Equal(_scope.SystemdScopeArguments, invocation.Arguments.TakeWhile(argument => argument == "--user"));
            string[] rest = invocation.Arguments.Skip(_scope.SystemdScopeArguments.Count()).ToArray();
            if (rest[0] != "daemon-reload")
            {
                Assert.Equal("updaemon.timer", rest[^1]);
            }

            OnVerb?.Invoke(rest[0]);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(FailOnce.Remove(rest[0]) ? Failed($"{rest[0]} was refused.") : Answer(rest[0]));
        }

        private static ProcessRunner.Result Failed(string error) => new ProcessRunner.Result(1, string.Empty, error + "\n");

        private static ProcessRunner.Result Said(string output) => new ProcessRunner.Result(0, output + "\n", string.Empty);

        private ProcessRunner.Result Answer(string verb)
        {
            bool exists = File.Exists(_timerUnitPath);
            switch (verb)
            {
                case "daemon-reload":
                    _loaded = exists ? File.ReadAllText(_timerUnitPath) : null;
                    break;
                case "is-enabled":
                    return new ProcessRunner.Result(exists && IsEnabled ? 0 : 1, !exists ? "not-found" : IsEnabled ? "enabled" : "disabled", string.Empty);
                case "show":
                    return Said($"ActiveState={(Running == null ? "inactive" : "active")}");
                case "enable" or "disable" when !exists:
                    return Failed("Unit file updaemon.timer does not exist.");
                case "enable" or "disable":
                    IsEnabled = verb == "enable";
                    break;
                case "stop" when _loaded == null && Running == null:
                    return Failed("Unit updaemon.timer not loaded.");
                case "stop":
                    Running = null;
                    break;
                case "restart" when _loaded == null || (Refused != null && _loaded.Contains(Refused)):
                    return Failed("Unit updaemon.timer has a bad unit file setting.");
                case "restart":
                    Running = _loaded;
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected systemctl {verb}.");
            }

            return Said(string.Empty);
        }
    }
}
