using Updaemon.Configuration;
using Updaemon.Interfaces;
using Updaemon.Models;
using Updaemon.Services;

namespace Updaemon.Conversion
{
    /// <summary>
    /// Moves updaemon's own versions from <see cref="UpdaemonScope.FormerUpdaemonVersionsDirectory"/>, where
    /// systemd cannot run them on an SELinux host, to <see cref="UpdaemonScope.UpdaemonVersionsDirectory"/>.
    /// Only the version the scope's <c>updaemon</c> command leads to is moved, whichever updaemon runs this:
    /// the rest of the former directory is removed with it. A move cut off at any step is finished by the next.
    /// </summary>
    public class UpdaemonVersionsMove : ILayoutUpgrade
    {
        private readonly UpdaemonScope _scope;
        private readonly UpdaemonVersionStore _versionStore;
        private readonly IOutputWriter _outputWriter;

        public UpdaemonVersionsMove(UpdaemonScope scope, UpdaemonVersionStore versionStore, IOutputWriter outputWriter)
        {
            _scope = scope;
            _versionStore = versionStore;
            _outputWriter = outputWriter;
        }

        private string Former => _scope.FormerUpdaemonVersionsDirectory;

        private string Versions => _scope.UpdaemonVersionsDirectory;

        public bool IsPending() => Directory.Exists(Former);

        public async Task<bool> RunAsync(bool dryRun, CancellationToken cancellationToken = default)
        {
            if (!IsPending())
            {
                _outputWriter.WriteLine($"updaemon's own versions are in {Versions}; there is nothing to move.");
                return true;
            }

            // Once the command leads into the new directory, or never led into the former one, nothing there runs.
            UpdaemonCommandTarget command = await _versionStore.ReadCommandTargetAsync(cancellationToken);
            LinkedUpdaemon? linked = command.VersionIn(Former);
            if (linked == null && command.LeadsThrough(Former))
            {
                // Only a link made by hand leads there in a shape updaemon does not write; removing it would break the command.
                string kept = $"{Former} stays: {_scope.UpdaemonCommandPath} leads into it, but not to a version kept there.";
                if (dryRun)
                {
                    _outputWriter.WriteLine($"Moving updaemon's own versions would do nothing: {kept}");
                    return true;
                }

                _outputWriter.WriteError($"Warning: {kept} Link the command to another updaemon, or install updaemon again, and the next run removes it.");
                return false;
            }

            if (dryRun)
            {
                _outputWriter.WriteLine("Moving updaemon's own versions would:");
                if (linked != null)
                {
                    _outputWriter.WriteLine($"  copy updaemon {linked.Version}, which {_scope.UpdaemonCommandPath} leads to, into {Versions}, run it there and link the command to the copy");
                }

                _outputWriter.WriteLine($"  remove {Former}");
                return true;
            }

            // Each step leaves a layout that runs: the command is linked only to a complete copy that ran, and the
            // former directory goes only once the command leads elsewhere. So a step that fails stops neither this
            // run's command nor, through it, the self-update that may bring a fix; the next run takes it from there.
            try
            {
                if (linked != null)
                {
                    await _versionStore.PlaceCopyAsync(linked.Version, linked.Binary, cancellationToken);
                }

                Directory.Delete(Former, recursive: true);
            }
            // Placing the copy fails one way, saying why; removing the former directory as the file system does.
            catch (Exception ex) when (ex is UpdaemonPlacementException or IOException or UnauthorizedAccessException)
            {
                _outputWriter.WriteError($"Warning: could not move updaemon's own versions to {Versions}: {ex.Message.TrimEnd('.')}. The next run tries again.");
                return false;
            }

            _outputWriter.WriteLine(linked != null
                ? $"Moved updaemon {linked.Version} to {Versions} and removed {Former}."
                : $"Removed {Former}, which {_scope.UpdaemonCommandPath} does not lead into; updaemon keeps its versions in {Versions}.");
            return true;
        }
    }
}
