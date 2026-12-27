using Updaemon.Commands;
using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Models;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Commands
{
    public class CommandExecutorTests
    {
        private static readonly UpdaemonVersion RunningVersion = UpdaemonVersion.FromAssembly(new Version(1, 2, 0, 0));

        private static readonly UpdaemonScope Scope = UpdaemonScope.ForUser(new HostPlatform(false, "linux-arm64"), 1000, "ada", "/home/ada", null, null);

        private static CommandExecutor Executor(MockCommandFactory factory, MockOutputWriter outputWriter, MockRunLock? runLock = null, params MockLayoutUpgrade[] upgrades) =>
            new CommandExecutor(factory, outputWriter, runLock ?? new MockRunLock(), RunningVersion, new LayoutUpgrades(upgrades), Scope);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ExecuteAsync_PendingUpgrade_RunsOnceUnderTheLockBeforeTheCommand(bool changesState)
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockRunLock runLock = new MockRunLock();
            bool heldWhileUpgrading = false;
            MockLayoutUpgrade upgrade = new MockLayoutUpgrade { Pending = true, OnRun = () => heldWhileUpgrading = runLock.IsHeld };
            bool upgradedFirst = false;
            factory.RegisterCommand("cmd", new MockCommand { Name = "cmd", Changes = changesState, OnExecute = () => upgradedFirst = upgrade.Runs.Count == 1 });
            CommandExecutor executor = Executor(factory, new MockOutputWriter(), runLock, upgrade);

            await executor.ExecuteAsync(new[] { "cmd" });
            await executor.ExecuteAsync(new[] { "cmd" });

            Assert.True(upgradedFirst);
            Assert.True(heldWhileUpgrading);
            Assert.Equal(new[] { false }, upgrade.Runs);
            Assert.Equal(changesState ? 2 : 1, runLock.Acquisitions);
        }

        [Fact]
        public async Task ExecuteAsync_PendingUpgrades_RunInOrderAfterOneAnnouncement()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockOutputWriter output = new MockOutputWriter();
            MockRunLock runLock = new MockRunLock();
            List<string> ran = new List<string>();
            MockLayoutUpgrade first = new MockLayoutUpgrade { Pending = true, OnRun = () => ran.Add("first") };
            MockLayoutUpgrade done = new MockLayoutUpgrade { Pending = false, OnRun = () => ran.Add("done") };
            MockLayoutUpgrade second = new MockLayoutUpgrade { Pending = true, OnRun = () => ran.Add("second") };
            factory.RegisterCommand("status", new MockCommand { Name = "status", Changes = false, OnExecute = () => ran.Add("status") });

            int exitCode = await Executor(factory, output, runLock, first, done, second).ExecuteAsync(new[] { "status" });

            Assert.Equal(0, exitCode);
            Assert.Equal(new[] { "first", "second", "status" }, ran);
            Assert.Equal(new[] { Scope.Announcement }, output.Messages);
            Assert.Equal(1, runLock.Acquisitions);
        }

        [Fact]
        public async Task ExecuteAsync_UpgradedByAnotherUpdaemonWhileWaitingForTheLock_IsNotUpgradedAgain()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockLayoutUpgrade upgrade = new MockLayoutUpgrade { Pending = true };
            MockRunLock runLock = new MockRunLock { OnAcquire = () => upgrade.Pending = false };
            factory.RegisterCommand("status", new MockCommand { Name = "status", Changes = false });

            int exitCode = await Executor(factory, new MockOutputWriter(), runLock, upgrade).ExecuteAsync(new[] { "status" });

            Assert.Equal(0, exitCode);
            Assert.Empty(upgrade.Runs);
        }

        [Fact]
        public async Task ExecuteAsync_UpgradeLeavesSomethingOut_StillRunsTheNextUpgradeAndTheCommand()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand command = new MockCommand { Name = "status", Changes = false };
            factory.RegisterCommand("status", command);
            MockLayoutUpgrade partial = new MockLayoutUpgrade { Pending = true, Result = false };
            MockLayoutUpgrade next = new MockLayoutUpgrade { Pending = true };

            int exitCode = await Executor(factory, new MockOutputWriter(), null, partial, next).ExecuteAsync(new[] { "status", "x" });

            Assert.Equal(0, exitCode);
            Assert.Equal(new[] { false }, next.Runs);
            Assert.Equal(new[] { "x" }, command.ReceivedArgs);
        }

        [Fact]
        public async Task ExecuteAsync_UpgradeFails_ReportsItAndRunsNeitherTheNextUpgradeNorTheCommand()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand command = new MockCommand { Name = "status", Changes = false };
            factory.RegisterCommand("status", command);
            MockOutputWriter output = new MockOutputWriter();
            MockLayoutUpgrade failing = new MockLayoutUpgrade { Pending = true, Failure = new IOException("disk full") };
            MockLayoutUpgrade next = new MockLayoutUpgrade { Pending = true };

            int exitCode = await Executor(factory, output, null, failing, next).ExecuteAsync(new[] { "status" });

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { "Error: disk full" }, output.Errors);
            Assert.Empty(next.Runs);
            Assert.Null(command.ReceivedArgs);
        }

        [Theory]
        [InlineData(false, 0)]
        [InlineData(true, 1)]
        public async Task ExecuteAsync_CommandThatDoesNotNeedTheCurrentLayout_RunsNoUpgrade(bool changesState, int expectedAcquisitions)
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockRunLock runLock = new MockRunLock();
            MockCommand command = new MockCommand { Name = "cmd", Changes = changesState, NeedsLayout = false };
            factory.RegisterCommand("cmd", command);
            MockLayoutUpgrade upgrade = new MockLayoutUpgrade { Pending = true };

            int exitCode = await Executor(factory, new MockOutputWriter(), runLock, upgrade).ExecuteAsync(new[] { "cmd", "x" });

            Assert.Equal(0, exitCode);
            // Whether it needs the current layout is the command's to say from its own arguments, as for changing state.
            Assert.Equal(new[] { "x" }, command.NeedsCurrentLayoutArgs);
            Assert.Empty(upgrade.Runs);
            Assert.Equal(expectedAcquisitions, runLock.Acquisitions);
        }

        [Theory]
        [InlineData("--version")]
        [InlineData("help")]
        [InlineData("migrate")]
        public async Task ExecuteAsync_PendingUpgrade_IsNotRunByVersionHelpOrMigrateItself(string commandName)
        {
            MockCommandFactory factory = new MockCommandFactory();
            factory.RegisterCommand("migrate", new MigrateCommand(new LayoutUpgrades(), new MockOutputWriter()));
            MockLayoutUpgrade upgrade = new MockLayoutUpgrade { Pending = true };

            await Executor(factory, new MockOutputWriter(), null, upgrade).ExecuteAsync(new[] { commandName });

            Assert.Empty(upgrade.Runs);
        }

        [Fact]
        public async Task ExecuteAsync_VersionFlag_PrintsTheReleaseVersionOnly()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "--version" });

            Assert.Equal(0, exitCode);
            Assert.Equal(new[] { "1.2.0" }, outputWriter.Messages);
        }

        [Fact]
        public async Task ExecuteAsync_VersionFlagWithAnArgument_ShowsItsUsage()
        {
            MockOutputWriter outputWriter = new MockOutputWriter();

            int exitCode = await Executor(new MockCommandFactory(), outputWriter).ExecuteAsync(new[] { "--version", "x" });

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { "Usage: updaemon --version" }, outputWriter.Errors);
        }

        [Fact]
        public async Task ExecuteAsync_NoArgs_ReturnsErrorCode()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(Array.Empty<string>());

            Assert.Equal(1, exitCode);
        }

        [Fact]
        public async Task ExecuteAsync_UnknownCommand_ReturnsErrorCode()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "unknown" });

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { "Unknown command 'unknown'. Run 'updaemon help' to list the commands." }, outputWriter.Errors);
            Assert.Empty(outputWriter.Messages);
        }

        [Theory]
        [InlineData("instal", "install")]
        [InlineData("upadte", "update")]
        [InlineData("Stauts", "status")]
        public async Task ExecuteAsync_CloseToACommand_SuggestsIt(string typed, string suggested)
        {
            MockCommandFactory factory = new MockCommandFactory();
            foreach (string name in new[] { "install", "update", "status", "set", "unset" })
            {
                factory.RegisterCommand(name, new MockCommand { Name = name });
            }

            MockOutputWriter outputWriter = new MockOutputWriter();

            int exitCode = await Executor(factory, outputWriter).ExecuteAsync(new[] { typed });

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { $"Unknown command '{typed}'. Did you mean '{suggested}'? Run 'updaemon help' to list the commands." }, outputWriter.Errors);
        }

        [Fact]
        public async Task ExecuteAsync_RoutesToCorrectCommand()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand updateCommand = new MockCommand { Name = "update" };
            factory.RegisterCommand("update", updateCommand);
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "update", "my-app" });

            Assert.Equal(0, exitCode);
            Assert.Equal(new[] { "my-app" }, updateCommand.ReceivedArgs);
        }

        [Theory]
        [InlineData(true, 1)]
        [InlineData(false, 0)]
        public async Task ExecuteAsync_HoldsTheLockAndNamesTheScopeOnlyForCommandsThatChangeState(bool changesState, int expectedAcquisitions)
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockRunLock runLock = new MockRunLock();
            MockOutputWriter outputWriter = new MockOutputWriter();
            bool heldDuringRun = false;
            List<string>? printedBeforeRun = null;
            MockCommand command = new MockCommand
            {
                Name = "cmd",
                Changes = changesState,
                OnExecute = () =>
                {
                    heldDuringRun = runLock.IsHeld;
                    printedBeforeRun = outputWriter.Messages.ToList();
                },
            };
            factory.RegisterCommand("cmd", command);
            CommandExecutor executor = Executor(factory, outputWriter, runLock);

            await executor.ExecuteAsync(new[] { "cmd", "x" });

            // Whether it changes state is the command's to say from its own arguments, as plain 'timer' only shows.
            Assert.Equal(new[] { "x" }, command.ChangesStateArgs);
            Assert.Equal(expectedAcquisitions, runLock.Acquisitions);
            Assert.Equal(changesState, heldDuringRun);
            Assert.False(runLock.IsHeld);
            Assert.NotNull(printedBeforeRun);
            Assert.Equal(changesState ? new[] { Scope.Announcement } : Array.Empty<string>(), printedBeforeRun);
        }

        [Fact]
        public async Task ExecuteAsync_CommandThrowsException_ReturnsErrorCode()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand failingCommand = new MockCommand
            {
                Name = "test",
                ExceptionToThrow = new InvalidOperationException("Test error")
            };
            factory.RegisterCommand("test", failingCommand);
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "test" });

            Assert.Equal(1, exitCode);
            Assert.Contains("Error: Test error", outputWriter.Errors);
        }

        [Fact]
        public async Task ExecuteAsync_NoUserServiceManager_ExitsWithItsOwnCodeForInstallSh()
        {
            MockCommandFactory factory = new MockCommandFactory();
            factory.RegisterCommand("timer", new MockCommand { Name = "timer", ExceptionToThrow = new ServiceManagerUnreachableException("Cannot reach it.") });
            MockOutputWriter outputWriter = new MockOutputWriter();

            int exitCode = await Executor(factory, outputWriter).ExecuteAsync(new[] { "timer" });

            Assert.Equal(3, exitCode);
            Assert.Equal(new[] { "Error: Cannot reach it." }, outputWriter.Errors);
        }

        [Fact]
        public async Task ExecuteAsync_HelpCommand_ShowsGeneralHelp()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand cmd1 = new MockCommand { Name = "update", Description = "Update services" };
            MockCommand cmd2 = new MockCommand { Name = "new", Description = "Create service" };
            factory.RegisterCommand("update", cmd1);
            factory.RegisterCommand("new", cmd2);
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "help" });

            Assert.Equal(0, exitCode);
            Assert.Contains("Available Commands:", outputWriter.Messages);
            Assert.Contains("update", string.Join(" ", outputWriter.Messages));
            Assert.Contains("new", string.Join(" ", outputWriter.Messages));
            Assert.Contains(outputWriter.Messages, line => line.TrimStart().StartsWith("help publishing "));
        }

        [Theory]
        [InlineData("publishing")]
        [InlineData("PUBLISHING")]
        public async Task ExecuteAsync_HelpPublishing_PrintsTheRepositorysGuideFromItsTitle(string topic)
        {
            MockOutputWriter outputWriter = new MockOutputWriter();

            int exitCode = await Executor(new MockCommandFactory(), outputWriter).ExecuteAsync(new[] { "help", topic });

            Assert.Equal(0, exitCode);
            string guide = File.ReadAllText(RepositoryFile("PublishingWithUpdaemon.md"));
            // Its link back to the README leads nowhere in a terminal; the rest is printed as it is.
            Assert.Equal(new[] { guide[guide.IndexOf("# Publishing with Updaemon", StringComparison.Ordinal)..] }, outputWriter.Messages.Select(line => line + "\n"));
        }

        private static string RepositoryFile(string name)
        {
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Updaemon.sln")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("Updaemon.sln was not found above the test binaries."), name);
        }

        [Fact]
        public async Task ExecuteAsync_HelpCommand_ShowsSpecificCommandHelp()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand updateCommand = new MockCommand
            {
                Name = "update",
                DetailedHelp = "Update Command Help"
            };
            factory.RegisterCommand("update", updateCommand);
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "help", "update" });

            Assert.Equal(0, exitCode);
            Assert.Contains("Update Command Help", outputWriter.Messages);
        }

        [Fact]
        public async Task ExecuteAsync_HelpCommand_UnknownCommand_ShowsError()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "help", "unknown" });

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { "Unknown command 'unknown'. Run 'updaemon help' to list the commands." }, outputWriter.Errors);
        }

        [Fact]
        public async Task ExecuteAsync_HelpCloseToATopic_SuggestsIt()
        {
            MockOutputWriter outputWriter = new MockOutputWriter();

            int exitCode = await Executor(new MockCommandFactory(), outputWriter).ExecuteAsync(new[] { "help", "publising" });

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { "Unknown command 'publising'. Did you mean 'publishing'? Run 'updaemon help' to list the commands." }, outputWriter.Errors);
        }

        [Fact]
        public async Task ExecuteAsync_CaseInsensitiveCommands_Success()
        {
            MockCommandFactory factory = new MockCommandFactory();
            MockCommand secretSetCommand = new MockCommand { Name = "secret-set" };
            factory.RegisterCommand("secret-set", secretSetCommand);
            MockOutputWriter outputWriter = new MockOutputWriter();
            CommandExecutor executor = Executor(factory, outputWriter);

            int exitCode = await executor.ExecuteAsync(new[] { "SECRET-SET", "github", "key", "value" });

            Assert.Equal(0, exitCode);
            Assert.Equal(new[] { "github", "key", "value" }, secretSetCommand.ReceivedArgs);
        }
    }
}
