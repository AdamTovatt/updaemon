using Updaemon.Configuration;
using Updaemon.Interfaces;
using Updaemon.Models;
using Updaemon.Services;

namespace Updaemon.Commands
{
    /// <summary>
    /// Handles the 'self-install' command: puts the updaemon that runs it in place as the scope's own, at its
    /// own version. install.sh runs it on the build it downloaded.
    /// </summary>
    public class SelfInstallCommand : ICommand
    {
        private readonly UpdaemonVersionStore _versionStore;
        private readonly IOutputWriter _outputWriter;
        private readonly UpdaemonScope _scope;
        private readonly UpdaemonVersion _runningVersion;
        private readonly RunningExecutable _runningExecutable;

        public SelfInstallCommand(
            UpdaemonVersionStore versionStore,
            IOutputWriter outputWriter,
            UpdaemonScope scope,
            UpdaemonVersion runningVersion,
            RunningExecutable runningExecutable)
        {
            _versionStore = versionStore;
            _outputWriter = outputWriter;
            _scope = scope;
            _runningVersion = runningVersion;
            _runningExecutable = runningExecutable;
        }

        /// <summary>The directories commands are looked up in, as <c>PATH</c> lists them.</summary>
        internal string? SearchPath { get; init; } = Environment.GetEnvironmentVariable("PATH");

        /// <summary>What the command is run as: install.sh runs the build it downloaded with it.</summary>
        internal const string CommandName = "self-install";

        public string Name => CommandName;

        public string Description => "Install this updaemon as the updaemon command";

        public string Usage => "updaemon self-install";

        public bool ChangesState(string[] args) => true;

        /// <summary>
        /// It puts itself in place first, so the layout upgrades run from it, with the next command: an updaemon
        /// 0.x setup is never converted while the updaemon command is still updaemon 0.x.
        /// </summary>
        public bool NeedsCurrentLayout(string[] args) => false;

        public async Task<int> ExecuteAsync(string[] args, CancellationToken cancellationToken = default)
        {
            ArgumentParser parser = new ArgumentParser(args);
            if (parser.GetUnknownFlags() is [string unknown, ..])
            {
                return _outputWriter.FailUnknownOption(unknown);
            }

            if (parser.Positionals is not [])
            {
                return _outputWriter.FailUsage(this);
            }

            try
            {
                await _versionStore.PlaceCopyAsync(_runningVersion, _runningExecutable.Path, cancellationToken);
            }
            catch (UpdaemonPlacementException ex)
            {
                return _outputWriter.Fail($"updaemon {_runningVersion} was not installed: {ex.Message.TrimEnd('.')}.");
            }

            _outputWriter.WriteLine($"Installed updaemon {_runningVersion} at {_scope.UpdaemonCommandPath}.");
            // Run as root, through sudo, PATH is sudo's own, not the one commands are run with.
            if (!_scope.IsSystem)
            {
                PathHint.WriteIfNeeded(_outputWriter, SearchPath, _scope.BinDirectory, UpdaemonScope.UpdaemonCommandName);
            }

            return 0;
        }

        public string GetDetailedHelp()
        {
            return """
                Self-Install Command

                Usage:
                  updaemon self-install

                Description:
                  Installs the updaemon you run as this scope's updaemon command:
                  system-wide as root, or your own. It is copied in beside updaemon's other
                  versions, must run there, and only then is the updaemon command switched
                  to it, in one step. The version the command led to before is kept for going
                  back by hand, and updaemon's other versions are deleted. install.sh runs
                  this on the build it downloaded and checked.

                Examples:
                  sudo ./updaemon self-install
                """;
        }
    }
}
