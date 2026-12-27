using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Interfaces;
using Updaemon.Models;

namespace Updaemon.Commands
{
    /// <summary>
    /// Parses CLI arguments and executes the appropriate command.
    /// </summary>
    public class CommandExecutor
    {
        private readonly ICommandFactory _commandFactory;
        private readonly IOutputWriter _outputWriter;
        private readonly IRunLock _runLock;
        private readonly UpdaemonVersion _version;
        private readonly LayoutUpgrades _upgrades;
        private readonly UpdaemonScope _scope;

        public CommandExecutor(ICommandFactory commandFactory, IOutputWriter outputWriter, IRunLock runLock, UpdaemonVersion version, LayoutUpgrades upgrades, UpdaemonScope scope)
        {
            _scope = scope;
            _commandFactory = commandFactory;
            _outputWriter = outputWriter;
            _runLock = runLock;
            _version = version;
            _upgrades = upgrades;
        }

        public async Task<int> ExecuteAsync(string[] args, CancellationToken cancellationToken = default)
        {
            if (args.Length == 0)
            {
                PrintGeneralHelp();
                return 1;
            }

            string commandName = args[0].ToLowerInvariant();

            // Flags in place of a command. Just the version: install.sh and self-update smoke-run a new updaemon with it.
            if (commandName == "--version")
            {
                if (args.Length > 1)
                {
                    _outputWriter.WriteError("Usage: updaemon --version");
                    return 1;
                }

                _outputWriter.WriteLine(_version.ToString());
                return 0;
            }

            if (commandName == "help" || commandName == "--help" || commandName == "-h")
            {
                if (args.Length > 1)
                {
                    if (HelpTopics.Find(args[1].ToLowerInvariant()) is HelpTopics.Topic topic)
                    {
                        // WriteLine ends the guide's last line itself.
                        _outputWriter.WriteLine(HelpTopics.Read(topic).TrimEnd('\n'));
                        return 0;
                    }

                    // Help for specific command: updaemon help update
                    try
                    {
                        ICommand cmd = _commandFactory.GetCommand(args[1].ToLowerInvariant());
                        PrintVersionHeader();
                        _outputWriter.WriteLine(cmd.GetDetailedHelp());
                        return 0;
                    }
                    catch (UnknownCommandException)
                    {
                        return FailUnknown(args[1], includeTopics: true);
                    }
                }
                else
                {
                    PrintGeneralHelp();
                    return 0;
                }
            }

            try
            {
                ICommand command = _commandFactory.GetCommand(commandName);
                string[] commandArgs = args[1..];

                // What an older updaemon left is upgraded once, before any command reads it, unless the command
                // runs the upgrades itself, as 'migrate' does, whose --dry-run must change nothing, or must run
                // before them, as 'self-install' does, so that they run from the updaemon it puts in place.
                bool upgradesFirst = command.NeedsCurrentLayout(commandArgs);
                if (!command.ChangesState(commandArgs) && !(upgradesFirst && _upgrades.AnyPending()))
                {
                    return await command.ExecuteAsync(commandArgs, cancellationToken);
                }

                // Scope is never silent where it matters: each run that may change state says whose apps it changes.
                _outputWriter.WriteLine(_scope.Announcement);
                using (await _runLock.AcquireAsync(cancellationToken))
                {
                    // Asked again under the lock: another command may have upgraded it meanwhile.
                    if (upgradesFirst)
                    {
                        await _upgrades.RunPendingAsync(cancellationToken);
                    }

                    return await command.ExecuteAsync(commandArgs, cancellationToken);
                }
            }
            catch (UnknownCommandException)
            {
                return FailUnknown(args[0], includeTopics: false);
            }
            catch (ServiceManagerUnreachableException ex)
            {
                _outputWriter.WriteError($"Error: {ex.Message}");
                return ServiceManagerUnreachableException.ExitCode;
            }
            catch (Exception ex)
            {
                _outputWriter.WriteError($"Error: {ex.Message}");
                return 1;
            }
        }

        /// <summary>
        /// One line instead of the whole help: the name, the closest command (or help topic) within
        /// two edits if there is one, and where the list is.
        /// </summary>
        private int FailUnknown(string name, bool includeTopics)
        {
            IEnumerable<string> known = _commandFactory.GetAllCommands().Select(command => command.Name);
            if (includeTopics)
            {
                known = known.Concat(HelpTopics.All.Select(topic => topic.Name));
            }

            string? closest = known
                .Select(candidate => (Name: candidate, Distance: TextDistance.Between(name.ToLowerInvariant(), candidate)))
                .Where(match => match.Distance <= 2)
                .OrderBy(match => match.Distance)
                .ThenBy(match => match.Name, StringComparer.Ordinal)
                .Select(match => match.Name)
                .FirstOrDefault();

            string suggestion = closest == null ? string.Empty : $" Did you mean '{closest}'?";
            _outputWriter.WriteError($"Unknown command '{name}'.{suggestion} Run 'updaemon help' to list the commands.");
            return 1;
        }

        private void PrintVersionHeader()
        {
            _outputWriter.WriteLine($"updaemon v{_version}");
            _outputWriter.WriteLine("");
        }

        private void PrintGeneralHelp()
        {
            PrintVersionHeader();
            _outputWriter.WriteLine("Service update daemon");
            _outputWriter.WriteLine("");
            _outputWriter.WriteLine("Usage:");
            _outputWriter.WriteLine("  updaemon <command> [arguments]");
            _outputWriter.WriteLine("  updaemon help <command>    Show detailed help for a command");
            _outputWriter.WriteLine("");
            _outputWriter.WriteLine("Available Commands:");

            // Auto-generate from registered commands!
            foreach (ICommand command in _commandFactory.GetAllCommands())
            {
                _outputWriter.WriteLine($"  {command.Name,-20} {command.Description}");
            }

            _outputWriter.WriteLine("");
            _outputWriter.WriteLine("Guides:");
            foreach (HelpTopics.Topic topic in HelpTopics.All)
            {
                _outputWriter.WriteLine($"  {"help " + topic.Name,-20} {topic.Description}");
            }

            _outputWriter.WriteLine("");
            _outputWriter.WriteLine("Use 'updaemon help <command>' for detailed information about a command.");
        }
    }
}
