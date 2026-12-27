using System.ComponentModel;
using Updaemon.Configuration;
using Updaemon.Interfaces;
using Updaemon.IO;
using Updaemon.Models;

namespace Updaemon.Services
{
    /// <summary>
    /// Updaemon's own versions on disk, one directory each in <see cref="UpdaemonScope.UpdaemonVersionsDirectory"/>,
    /// and the scope's <c>updaemon</c> command, which links to one of them: puts a version in place, finds the one
    /// linked and prunes the others. A version's binary is always created in its own directory, never moved there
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
        internal TimeSpan SmokeRunTimeout { get; init; } = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Puts <paramref name="version"/> in place as the scope's updaemon. Its binary is written in the version's
        /// directory, which everyone may enter, and everyone may run it. It must then run there as that version
        /// (<c>--version</c>) before it replaces any copy in that directory and the command is linked to it, last,
        /// in one step. Then only it and the version the command led to before are kept, for going back by hand.
        /// When anything fails, the command still leads where it did, to a complete binary that ran, and no copy
        /// is left of a version it does not lead to.
        /// </summary>
        /// <param name="write">Creates the binary at the path it is given; throws, saying why, when it cannot.</param>
        /// <exception cref="UnrunnableBuildException">The binary does not run as <paramref name="version"/>.</exception>
        public async Task PlaceAsync(UpdaemonVersion version, Func<string, CancellationToken, Task> write, CancellationToken cancellationToken = default)
        {
            UpdaemonVersion? previous = (await FindLinkedAsync(cancellationToken))?.Version;
            string binary = _scope.GetUpdaemonBinaryPath(version);
            string directory = Path.GetDirectoryName(binary)!;
            string partial = binary + PartialSuffix;
            try
            {
                await CreateDirectoryOthersCanEnterAsync(_scope.UpdaemonVersionsDirectory, cancellationToken);
                await CreateDirectoryOthersCanEnterAsync(directory, cancellationToken);

                // Left by a placement that was killed. Each one runs under the scope's lock, so no other writes it now.
                Files.DeleteIfExists(partial);
                await write(partial, cancellationToken);
                File.SetUnixFileMode(partial, AtomicFile.Executable);
                await SmokeRunAsync(partial, version, cancellationToken);
                File.Move(partial, binary, overwrite: true);
            }
            catch
            {
                Files.TryDelete(() => Files.DeleteIfExists(partial));
                // Only when empty: a copy of the version that was there stays.
                Files.TryDelete(() => Directory.Delete(directory, recursive: false));
                throw;
            }

            try
            {
                Directory.CreateDirectory(_scope.BinDirectory);
                await _symlinkManager.CreateOrUpdateSymlinkAsync(_scope.UpdaemonCommandPath, binary, cancellationToken: cancellationToken);
            }
            catch
            {
                // Never linked, so nothing runs it: no copy is left beside the version the command leads to.
                if (version != previous)
                {
                    Files.TryDelete(() => Directory.Delete(directory, recursive: true));
                }

                throw;
            }

            Prune(keep: previous == null ? new[] { version } : new[] { version, previous });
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

        /// <summary>
        /// The version the command leads to among those in <paramref name="versionsDirectory"/>, kept as updaemon
        /// keeps its own (<c>&lt;version&gt;/updaemon</c>), with the binary it leads to there. The command's link is
        /// followed one step, as updaemon writes it, and then all the way; directories are compared with links
        /// followed, in their parents too. Null when it leads to no such version: it is missing, a plain file, a
        /// link to a file that is gone, or a link to a file elsewhere.
        /// </summary>
        public async Task<LinkedUpdaemon?> FindLinkedInAsync(string versionsDirectory, CancellationToken cancellationToken = default)
        {
            string? linked = await _symlinkManager.ReadSymlinkAsync(_scope.UpdaemonCommandPath, cancellationToken);
            foreach (string? binary in new[] { linked, LibC.RealPath(_scope.UpdaemonCommandPath) })
            {
                if (binary != null && VersionOf(binary, versionsDirectory) is UpdaemonVersion version)
                {
                    return new LinkedUpdaemon(version, binary);
                }
            }

            return null;
        }

        /// <summary>
        /// Whether the command leads to a file through <paramref name="directory"/>, by the step its link takes or by
        /// where it ends: removing the directory would leave the command leading nowhere.
        /// </summary>
        public async Task<bool> LeadsThroughAsync(string directory, CancellationToken cancellationToken = default)
        {
            string? within = LibC.RealPath(directory);
            if (within == null || !File.Exists(_scope.UpdaemonCommandPath))
            {
                return false;
            }

            string? linked = await _symlinkManager.ReadSymlinkAsync(_scope.UpdaemonCommandPath, cancellationToken);
            string? step = linked == null ? null : LibC.RealPath(Path.GetDirectoryName(linked)!);
            return new[] { step, LibC.RealPath(_scope.UpdaemonCommandPath) }
                .Any(path => path != null && (path == within || path.StartsWith(within + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
        }

        /// <summary>The kept version the command leads to, or null when it leads to none.</summary>
        private Task<LinkedUpdaemon?> FindLinkedAsync(CancellationToken cancellationToken) =>
            FindLinkedInAsync(_scope.UpdaemonVersionsDirectory, cancellationToken);

        /// <summary>The version whose binary <paramref name="binary"/> is among those in <paramref name="versionsDirectory"/>, or null when it is none.</summary>
        private static UpdaemonVersion? VersionOf(string binary, string versionsDirectory)
        {
            if (Path.GetFileName(binary) != UpdaemonScope.UpdaemonBinaryName || !File.Exists(binary))
            {
                return null;
            }

            string versionDirectory = Path.GetDirectoryName(binary)!;
            string? directory = Path.GetDirectoryName(versionDirectory);
            if (directory == null || LibC.RealPath(directory) is not string real || real != LibC.RealPath(versionsDirectory))
            {
                return null;
            }

            return UpdaemonVersion.TryParse(Path.GetFileName(versionDirectory), out UpdaemonVersion? version) ? version : null;
        }

        /// <summary>Runs <paramref name="binary"/> with <c>--version</c>; throws, saying why, when it does not print <paramref name="version"/>.</summary>
        private async Task SmokeRunAsync(string binary, UpdaemonVersion version, CancellationToken cancellationToken)
        {
            ProcessRunner.Result smoke;
            try
            {
                smoke = await ProcessRunner.RunAsync(new ProcessInvocation(binary, new[] { "--version" }) { Timeout = SmokeRunTimeout }, cancellationToken);
            }
            catch (Win32Exception ex)
            {
                throw new UnrunnableBuildException($"it does not run: {ex.Message.TrimEnd('.')}", ex);
            }
            catch (TimeoutException ex)
            {
                throw new UnrunnableBuildException($"'updaemon --version' did not finish within {SmokeRunTimeout.TotalSeconds} seconds", ex);
            }

            string printed = smoke.StdOut.Trim();
            if (!smoke.Success || printed != version.ToString())
            {
                throw new UnrunnableBuildException($"'updaemon --version' exited {smoke.ExitCode} printing '{printed}' instead of '{version}'");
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
        /// Creates the directory, readable and searchable by everyone whatever the umask, as other users run the
        /// system scope's updaemon from it; what else its mode allows is left as it is.
        /// </summary>
        private async Task CreateDirectoryOthersCanEnterAsync(string directory, CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(directory);
            await _filePermissionManager.MakeDirectoryEnterableAsync(directory, cancellationToken);
        }
    }
}
