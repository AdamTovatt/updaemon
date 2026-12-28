using System.ComponentModel;
using Updaemon.Configuration;
using Updaemon.Interfaces;
using Updaemon.IO;
using Updaemon.Models;

namespace Updaemon.Services
{
    /// <summary>
    /// Updaemon's own versions on disk, one directory each in <see cref="UpdaemonScope.UpdaemonVersionsDirectory"/>,
    /// and the scope's <c>updaemon</c> command, which links to one of them: puts a version in place, reads where the
    /// command leads and prunes the others. A version's binary is always created in its own directory, never moved there
    /// from elsewhere: a file keeps the SELinux label of the directory it was created in, and systemd may run one
    /// with the label of the apps' directories, but not one from the scope's root or a temp folder.
    /// </summary>
    public class UpdaemonVersionStore
    {
        /// <summary>What a binary is called in its version's directory until it is complete and has run.</summary>
        private const string PartialSuffix = ".partial";

        private readonly UpdaemonScope _scope;
        private readonly ISymlinkManager _symlinkManager;
        private readonly IFilePermissionManager _filePermissionManager;

        public UpdaemonVersionStore(UpdaemonScope scope, ISymlinkManager symlinkManager, IFilePermissionManager filePermissionManager)
        {
            _scope = scope;
            _symlinkManager = symlinkManager;
            _filePermissionManager = filePermissionManager;
        }

        /// <summary>How long a build's <c>--version</c> may take; a build that hangs is not put in place.</summary>
        internal TimeSpan SmokeRunTimeout { get; init; } = DefaultSmokeRunTimeout;

        internal static readonly TimeSpan DefaultSmokeRunTimeout = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Puts <paramref name="version"/> in place as the scope's updaemon. Its binary is written in the version's
        /// directory, which everyone may enter, and everyone may run it. It must then run there as that version
        /// (<c>--version</c>) before it replaces any copy in that directory and the command is linked to it, last,
        /// in one step. Then, unless the command led to it already, only it and the version the command led to
        /// before are kept, for going back by hand.
        /// When anything fails, the command still leads where it did, to a complete binary that ran, and nothing
        /// is left of a version it does not lead to.
        /// </summary>
        /// <param name="write">Creates the binary at the path it is given; throws, saying why, when it cannot.</param>
        /// <exception cref="UpdaemonPlacementException">It was not put in place; the message says why.</exception>
        public async Task PlaceAsync(UpdaemonVersion version, Func<string, CancellationToken, Task> write, CancellationToken cancellationToken = default)
        {
            try
            {
                await PutInPlaceAsync(version, write, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new UpdaemonPlacementException(ex.Message, ex);
            }
        }

        private async Task PutInPlaceAsync(UpdaemonVersion version, Func<string, CancellationToken, Task> write, CancellationToken cancellationToken)
        {
            UpdaemonVersion? previous = (await ReadCommandTargetAsync(cancellationToken)).VersionIn(_scope.UpdaemonVersionsDirectory)?.Version;
            string binary = _scope.GetUpdaemonBinaryPath(version);
            string directory = Path.GetDirectoryName(binary)!;
            string partial = binary + PartialSuffix;
            try
            {
                await CreateDirectoryOthersCanEnterAsync(_scope.UpdaemonVersionsDirectory, cancellationToken);
                await CreateDirectoryOthersCanEnterAsync(directory, cancellationToken);

                // Left by a placement that was killed. Each one runs under the scope's lock, so no other writes it now.
                Files.DeleteIfExists(partial);
                try
                {
                    await write(partial, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // However the caller's step fails, such as a download refused for its checksum.
                    throw new UpdaemonPlacementException(ex.Message, ex);
                }

                File.SetUnixFileMode(partial, AtomicFile.Executable);
                await SmokeRunAsync(partial, version, cancellationToken);
                File.Move(partial, binary, overwrite: true);
            }
            catch
            {
                Files.TryDelete(() => Files.DeleteIfExists(partial));
                // Only when empty: a copy of the version that was there stays.
                Files.TryDelete(() => Directory.Delete(directory, recursive: false));
                Files.TryDelete(() => Directory.Delete(_scope.UpdaemonVersionsDirectory, recursive: false));
                throw;
            }

            try
            {
                _scope.CreateDirectory(_scope.BinDirectory);
                try
                {
                    await _symlinkManager.CreateOrUpdateSymlinkAsync(_scope.UpdaemonCommandPath, binary, cancellationToken: cancellationToken);
                }
                catch (InvalidOperationException ex)
                {
                    // A directory where the command goes, which is never replaced.
                    throw new UpdaemonPlacementException(ex.Message, ex);
                }
            }
            catch
            {
                // Never linked, so nothing runs it: no copy is left beside the version the command leads to.
                if (version != previous)
                {
                    Files.TryDelete(() => Directory.Delete(directory, recursive: true));
                    Files.TryDelete(() => Directory.Delete(_scope.UpdaemonVersionsDirectory, recursive: false));
                }

                throw;
            }

            // Putting the version the command leads to in place again adds none, so the one kept for going back stays.
            if (version != previous)
            {
                Prune(keep: previous == null ? new[] { version } : new[] { version, previous });
            }
        }

        /// <summary>Puts a copy of <paramref name="source"/> in place as <paramref name="version"/>, as <see cref="PlaceAsync"/> does.</summary>
        public Task PlaceCopyAsync(UpdaemonVersion version, string source, CancellationToken cancellationToken = default) =>
            PlaceAsync(
                version,
                (path, _) =>
                {
                    File.Copy(source, path);
                    return Task.CompletedTask;
                },
                cancellationToken);

        /// <summary>Reads where the scope's <c>updaemon</c> command leads.</summary>
        public async Task<UpdaemonCommandTarget> ReadCommandTargetAsync(CancellationToken cancellationToken = default)
        {
            string command = _scope.UpdaemonCommandPath;
            string? linkTarget = await _symlinkManager.ReadSymlinkAsync(command, cancellationToken);
            return new UpdaemonCommandTarget(linkTarget, File.Exists(command) ? LibC.RealPath(command) : null);
        }

        /// <summary>Runs <paramref name="binary"/> with <c>--version</c>; throws, saying why, when it does not print <paramref name="version"/>.</summary>
        private async Task SmokeRunAsync(string binary, UpdaemonVersion version, CancellationToken cancellationToken)
        {
            ProcessRunner.Result smoke;
            try
            {
                smoke = await ProcessRunner.RunAsync(new ProcessInvocation(binary, new[] { UpdaemonVersion.Flag }) { Timeout = SmokeRunTimeout }, cancellationToken);
            }
            catch (Win32Exception ex)
            {
                throw new UpdaemonPlacementException($"it does not run: {ex.Message.TrimEnd('.')}", ex);
            }
            catch (TimeoutException ex)
            {
                throw new UpdaemonPlacementException($"'updaemon --version' did not finish within {SmokeRunTimeout.TotalSeconds} seconds", ex);
            }

            string printed = smoke.StdOut.Trim();
            if (!smoke.Success || printed != version.ToString())
            {
                throw new UpdaemonPlacementException($"'updaemon --version' exited {smoke.ExitCode} printing '{printed}' instead of '{version}'");
            }
        }

        /// <summary>
        /// Deletes every version but those of <paramref name="keep"/>. What is not a version is left alone, as no
        /// placement makes one. Best effort: a version left is pruned by a later placement.
        /// </summary>
        private void Prune(IReadOnlyCollection<UpdaemonVersion> keep)
        {
            foreach (string directory in Directory.GetDirectories(_scope.UpdaemonVersionsDirectory))
            {
                if (UpdaemonVersion.TryParse(Path.GetFileName(directory), out UpdaemonVersion? version) && !keep.Contains(version))
                {
                    Files.TryDelete(() => Directory.Delete(directory, recursive: true));
                }
            }
        }

        /// <summary>
        /// Creates the directory as the scope creates its directories, and lets everyone read and search it, also when
        /// it was there already, as other users run the system scope's updaemon from it and the apps' versions are
        /// open the same way; what else its mode allows is left as it is.
        /// </summary>
        private async Task CreateDirectoryOthersCanEnterAsync(string directory, CancellationToken cancellationToken)
        {
            _scope.CreateDirectory(directory);
            await _filePermissionManager.MakeDirectoryEnterableAsync(directory, cancellationToken);
        }
    }
}
