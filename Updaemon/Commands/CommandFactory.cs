using Microsoft.Extensions.DependencyInjection;

namespace Updaemon.Commands
{
    /// <summary>
    /// Factory for creating command instances. AOT-friendly explicit registration.
    /// </summary>
    public class CommandFactory : ICommandFactory
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly Dictionary<string, Type> _commandTypes;

        public CommandFactory(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;

            // Explicit, AOT-friendly registration
            _commandTypes = new Dictionary<string, Type>
            {
                [InstallCommand.CommandName] = typeof(InstallCommand),
                [UpdateCommand.CommandName] = typeof(UpdateCommand),
                [SetCommand.CommandName] = typeof(SetCommand),
                [UnsetCommand.CommandName] = typeof(UnsetCommand),
                [SetArgsCommand.CommandName] = typeof(SetArgsCommand),
                [SetRestartCommand.CommandName] = typeof(SetRestartCommand),
                [RemoveCommand.CommandName] = typeof(RemoveCommand),
                [RollbackCommand.CommandName] = typeof(RollbackCommand),
                [StatusCommand.CommandName] = typeof(StatusCommand),
                [LogsCommand.CommandName] = typeof(LogsCommand),
                [DistInstallCommand.CommandName] = typeof(DistInstallCommand),
                [SelfUpdateCommand.CommandName] = typeof(SelfUpdateCommand),
                [SelfInstallCommand.CommandName] = typeof(SelfInstallCommand),
                [DistListCommand.CommandName] = typeof(DistListCommand),
                [SecretSetCommand.CommandName] = typeof(SecretSetCommand),
                [TimerCommand.CommandName] = typeof(TimerCommand),
                [MigrateCommand.CommandName] = typeof(MigrateCommand),
            };
        }

        public ICommand GetCommand(string name)
        {
            if (!_commandTypes.TryGetValue(name, out Type? commandType))
            {
                throw new UnknownCommandException(name);
            }

            return (ICommand)_serviceProvider.GetRequiredService(commandType);
        }

        public IEnumerable<ICommand> GetAllCommands()
        {
            // Create instances to get metadata (for help display)
            foreach (Type commandType in _commandTypes.Values)
            {
                yield return (ICommand)_serviceProvider.GetRequiredService(commandType);
            }
        }
    }
}

