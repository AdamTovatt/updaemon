using Updaemon.Conversion;
using Updaemon.Interfaces;

namespace Updaemon.Commands
{
    /// <summary>
    /// Handles the 'migrate' command: runs every upgrade of the scope's layout that is left to do, or previews them.
    /// </summary>
    public class MigrateCommand : ICommand
    {
        private readonly LayoutUpgrades _upgrades;
        private readonly IOutputWriter _outputWriter;

        public MigrateCommand(LayoutUpgrades upgrades, IOutputWriter outputWriter)
        {
            _upgrades = upgrades;
            _outputWriter = outputWriter;
        }

        /// <summary>What the command is run as.</summary>
        internal const string CommandName = "migrate";

        public string Name => CommandName;

        public string Description => "Convert an updaemon 0.x setup and move updaemon's own versions";

        public string Usage => "updaemon migrate [--dry-run]";

        public bool ChangesState(string[] args) => true;

        /// <summary>It runs the layout upgrades itself, a dry run without changing anything.</summary>
        public bool NeedsCurrentLayout(string[] args) => false;

        public async Task<int> ExecuteAsync(string[] args, CancellationToken cancellationToken = default)
        {
            ArgumentParser parser = new ArgumentParser(args, "--dry-run");
            if (parser.GetUnknownFlags("--dry-run") is [string unknown, ..])
            {
                return _outputWriter.FailUnknownOption(unknown);
            }

            if (parser.Positionals is not [])
            {
                return _outputWriter.FailUsage(this);
            }

            bool dryRun = parser.HasFlag("--dry-run");
            bool allUpgraded = await _upgrades.RunAllAsync(dryRun, cancellationToken);
            if (dryRun)
            {
                _outputWriter.WriteLine("Nothing was changed.");
            }

            return allUpgraded ? 0 : 1;
        }

        public string GetDetailedHelp()
        {
            return """
                Migrate Command

                Usage:
                  updaemon migrate [--dry-run]

                Description:
                  Upgrades what an older updaemon left in this scope, in order: converts an
                  updaemon 0.x setup, then moves updaemon's own versions from versions/ under
                  the scope's root to the updaemon directory beside the apps. You rarely need
                  to: the first command run in the scope but self-install (with sudo for a 0.x
                  setup) does both by itself. This command previews them, and converts what
                  an earlier conversion left out.

                  Each 0.x service or CLI tool becomes an app that keeps its versions, its
                  restart setting, as settings its unit's Environment= lines (on macOS, its
                  EnvironmentVariables), and as the user it runs as its unit's User= (on
                  macOS, UserName). A unit edited by hand in any other way is left alone and
                  reported: make it what updaemon 0.x wrote, then run this again.

                  A unit's drop-ins (<unit>.service.d/*.conf) are left in place and still
                  apply to the new unit, which has the same name; the report lists what each
                  still sets. As systemd reads them, the last User= wins, a drop-in's over
                  the unit's.
                  What the conversion replaces is kept in the 0.x-backup directory beside
                  config.json.

                  Of updaemon's own versions, only the one the updaemon command leads to is
                  moved; the old directory is then removed with the others.

                Options:
                  --dry-run   Show what would be done, and change nothing.

                Examples:
                  sudo updaemon migrate --dry-run
                  sudo updaemon migrate
                """;
        }
    }
}
