using Updaemon.Configuration;
using Updaemon.Interfaces;
using Updaemon.Models;

namespace Updaemon.Services
{
    /// <summary>
    /// Updates updaemon itself, at the end of <c>update</c>: the new version is downloaded into its own
    /// version directory, and <see cref="UpdaemonVersionStore"/> puts it in place once it has run there,
    /// switching the scope's <c>updaemon</c> link to it. Registry plugins follow on their next use (see
    /// <see cref="PluginProvider"/>), since only the new updaemon can tell whether they suit it.
    /// </summary>
    public class SelfUpdater
    {
        private readonly UpdaemonScope _scope;
        private readonly IConfigManager _configManager;
        private readonly IUpdaemonReleases _releases;
        private readonly UpdaemonVersionStore _versionStore;
        private readonly IOutputWriter _outputWriter;
        private readonly UpdaemonVersion _runningVersion;
        private readonly RunningExecutable _runningExecutable;

        public SelfUpdater(
            UpdaemonScope scope,
            IConfigManager configManager,
            IUpdaemonReleases releases,
            UpdaemonVersionStore versionStore,
            IOutputWriter outputWriter,
            UpdaemonVersion runningVersion,
            RunningExecutable runningExecutable)
        {
            _scope = scope;
            _configManager = configManager;
            _releases = releases;
            _versionStore = versionStore;
            _outputWriter = outputWriter;
            _runningVersion = runningVersion;
            _runningExecutable = runningExecutable;
        }

        /// <summary>When updating fails, the old version stays and the reason goes to <paramref name="failures"/>.</summary>
        public async Task RunAsync(UpdateFailures failures, CancellationToken cancellationToken = default)
        {
            if (await UpdateAsync(cancellationToken) is string problem)
            {
                failures.Report("updaemon", problem);
            }
        }

        /// <summary>Returns why updating failed, or null.</summary>
        private async Task<string?> UpdateAsync(CancellationToken cancellationToken)
        {
            UpdaemonConfig config = await _configManager.LoadConfigAsync(cancellationToken);
            if (!config.SelfUpdate)
            {
                return null;
            }

            if (!_runningExecutable.IsReachedThrough(_scope.UpdaemonCommandPath))
            {
                _outputWriter.WriteLine(
                    $"Self-update skipped: it replaces {_scope.UpdaemonCommandPath}, and this updaemon is {_runningExecutable.Path}.");
                return null;
            }

            UpdaemonVersion current = _runningVersion;
            UpdaemonVersion? latest;
            try
            {
                latest = await _releases.GetLatestVersionAsync(cancellationToken);
            }
            catch (Exception ex) when (IsRequestFailure(ex, cancellationToken))
            {
                return $"could not read its latest release: {ex.Message}";
            }

            if (latest == null)
            {
                return "could not read its latest release: its tag is not v<x.y.z>";
            }

            if (latest <= current)
            {
                _outputWriter.WriteLine($"updaemon is up to date ({current}).");
                return null;
            }

            try
            {
                await _versionStore.PlaceAsync(latest, (file, token) => DownloadAsync(latest, file, token), cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                return $"updating to {latest} failed: {ex.Message.TrimEnd('.')}. {current} stays.";
            }

            _outputWriter.WriteLine($"Updated updaemon from {current} to {latest}.");

            foreach (InstalledPluginInfo plugin in config.InstalledPlugins.Values.Where(plugin => plugin.Source is PluginSource.Url))
            {
                _outputWriter.WriteLine(
                    $"The '{plugin.Alias}' plugin was installed from a URL, so it is not updated with updaemon. " +
                    $"If it needs a newer build, reinstall it with 'updaemon dist-install --as {plugin.Alias} <url>'.");
            }

            return null;
        }

        /// <summary>A failed request, or one that timed out: a cancellation this run did not ask for.</summary>
        private static bool IsRequestFailure(Exception ex, CancellationToken cancellationToken)
        {
            return ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);
        }

        /// <summary>Downloads the build of <paramref name="release"/> to <paramref name="file"/>; throws, saying why, when it cannot.</summary>
        private async Task DownloadAsync(UpdaemonVersion release, string file, CancellationToken cancellationToken)
        {
            try
            {
                await _releases.DownloadAsync(release, file, cancellationToken);
            }
            catch (Exception ex) when (IsRequestFailure(ex, cancellationToken))
            {
                throw new InvalidOperationException($"the download failed: {ex.Message.TrimEnd('.')}", ex);
            }
        }
    }
}
