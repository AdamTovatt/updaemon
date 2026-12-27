using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Updaemon.Commands;
using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Interfaces;
using Updaemon.Services;

namespace Updaemon
{
    public class Program
    {
        public static async Task<int> Main(string[] args)
        {
            // Ctrl+C, a kill and a closed terminal all cancel the run instead of ending the process
            // outright, so it cleans up as it would on Ctrl+C: 'logs -f' stops its journalctl or tail.
            using CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
            Action<PosixSignalContext> cancel = context =>
            {
                context.Cancel = true;
                cancellationTokenSource.Cancel();
            };

            using (PosixSignalRegistration interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, cancel))
            using (PosixSignalRegistration terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, cancel))
            using (PosixSignalRegistration hangUp = PosixSignalRegistration.Create(PosixSignal.SIGHUP, cancel))
            {
                // Setup DI container
                ServiceCollection services = new ServiceCollection();
                ConfigureServices(services);

                ServiceProvider serviceProvider = services.BuildServiceProvider();

                // Execute command
                CommandExecutor executor = serviceProvider.GetRequiredService<CommandExecutor>();
                int exitCode = await executor.ExecuteAsync(args, cancellationTokenSource.Token);

                // Cleanup
                if (serviceProvider is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync();
                }
                else
                {
                    serviceProvider.Dispose();
                }

                return exitCode;
            }
        }

        private static void ConfigureServices(ServiceCollection services)
        {
            UpdaemonScope scope = UpdaemonScope.Detect();
            if (!scope.IsSystem && !scope.Platform.IsMacOS
                && LinuxServiceManager.UserRuntimeDirectory(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"), scope.UserId, Directory.Exists) is string runtimeDirectory)
            {
                // systemctl and journalctl, run as children, inherit it and so find the user's manager.
                Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtimeDirectory);
            }

            services.AddSingleton(scope);
            services.AddSingleton(scope.Platform);
            UpdaemonScope? otherScope = UpdaemonScope.DetectOther(scope);
            services.AddSingleton(otherScope == null ? OtherScopeApps.None : new OtherScopeApps(new ConfigManager(otherScope), otherScope.Owner));

            // Output writer
            services.AddSingleton<IOutputWriter, ConsoleOutputWriter>();
            services.AddSingleton<IRunLock, ScopeLock>();

            // Configuration and Secrets
            services.AddSingleton<IConfigManager, ConfigManager>();
            services.AddSingleton<ISecretsManager, SecretsManager>();

            // Service manager / timer manager: pick the OS-appropriate implementation.
            if (scope.Platform.IsMacOS)
            {
                services.AddSingleton<IServiceManager, MacServiceManager>();
                services.AddSingleton<ITimerManager, MacTimerManager>();
            }
            else
            {
                services.AddSingleton<IServiceManager, LinuxServiceManager>();
                services.AddSingleton<ITimerManager, LinuxTimerManager>();
            }

            // Other services
            services.AddSingleton<ISymlinkManager, SymlinkManager>();
            services.AddSingleton<IExecutableDetector, ExecutableDetector>();
            services.AddSingleton<IPrompter, ConsolePrompter>();
            services.AddSingleton<PluginCredentials>();
            services.AddSingleton<IUnitFileManager, UnitFileManager>();
            services.AddSingleton<IFilePermissionManager, FilePermissionManager>();
            services.AddSingleton<AppFileWriter>();
            services.AddSingleton<AppEntryStore>();
            services.AddSingleton<UpdateRunLog>();
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<IServiceDeployer, ServiceDeployer>();
            services.AddSingleton<VersionStore>();
            services.AddSingleton<SwitchRestorer>();
            services.AddSingleton<SwitchReadiness>();
            services.AddSingleton<AppPreparer>();
            services.AddSingleton<AppSwitcher>();
            services.AddSingleton<SettingsChanger>();
            services.AddSingleton<ExtensionCheck>();
            services.AddTransient<PluginSessions>();
            services.AddTransient<ReleaseStager>();
            services.AddTransient<AppUpdater>();
            services.AddTransient<ExtensionInstaller>();
            services.AddTransient<PluginProvider>();

            services.AddSingleton(UpdaemonVersion.Current);
            services.AddSingleton(RunningExecutable.Current);
            services.AddSingleton<IUpdaemonReleases, GitHubUpdaemonReleases>();
            services.AddSingleton<UpdaemonVersionStore>();
            services.AddTransient<SelfUpdater>();
            services.AddSingleton<IGitHubPluginReleases, GitHubPluginReleases>();
            services.AddTransient<GitHubPluginUpdater>();

            // Distribution service client: one for each plugin that runs
            services.AddSingleton<Func<IDistributionServiceClient>>(_ => () => new DistributionServiceClient(scope.Platform));

            // HTTP client for downloading plugins, and updaemon's own builds
            services.AddSingleton<HttpClient>();
            services.AddSingleton<IReleaseChecksums, ReleaseChecksums>();

            // Plugin resolution, download and installation
            services.AddSingleton<IPluginUrlResolver, GitHubPluginUrlResolver>();
            services.AddTransient<IPluginDownloader, PluginDownloader>();
            services.AddTransient<IPluginInstaller, PluginInstaller>();

            // Commands - transient (created per invocation)
            services.AddTransient<InstallCommand>();
            services.AddTransient<UpdateCommand>();
            services.AddTransient<SetCommand>();
            services.AddTransient<UnsetCommand>();
            services.AddTransient<SetArgsCommand>();
            services.AddTransient<SetRestartCommand>();
            services.AddTransient<RemoveCommand>();
            services.AddTransient<RollbackCommand>();
            services.AddTransient<StatusCommand>();
            services.AddTransient<LogsCommand>();
            services.AddTransient<DistInstallCommand>();
            services.AddTransient<SelfUpdateCommand>();
            services.AddTransient<SelfInstallCommand>();
            services.AddTransient<DistListCommand>();
            services.AddTransient<SecretSetCommand>();
            services.AddTransient<TimerCommand>();
            services.AddTransient<MigrateCommand>();
            services.AddTransient<ZeroXConverter>();
            services.AddTransient<UpdaemonVersionsMove>();
            services.AddTransient<LayoutUpgrades>();

            // Command infrastructure
            services.AddSingleton<ICommandFactory, CommandFactory>();
            services.AddSingleton<CommandExecutor>();
        }
    }
}
