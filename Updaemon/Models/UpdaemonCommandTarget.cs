using Updaemon.Configuration;
using Updaemon.IO;

namespace Updaemon.Models
{
    /// <summary>Where the scope's <c>updaemon</c> command leads: the path its link names and the file it ends at.</summary>
    /// <param name="LinkTarget">The path the command's link names, not followed any further; null when the command is no link, or leads nowhere.</param>
    /// <param name="RealPath">The file the command ends at, as realpath(3) gives it, with every link followed, in its parent directories too; null when it leads to no file.</param>
    public sealed record UpdaemonCommandTarget(string? LinkTarget, string? RealPath)
    {
        /// <summary>
        /// The version it ends at among those in <paramref name="versionsDirectory"/>, kept as updaemon keeps its own
        /// (<c>&lt;version&gt;/updaemon</c>), with that binary. Directories are compared with links followed, in their
        /// parents too. Null when it ends at no such version: the command is missing, a plain file, a link to a file
        /// that is gone, or a link to a file elsewhere, also through a link put by hand where a version's binary goes.
        /// </summary>
        public LinkedUpdaemon? VersionIn(string versionsDirectory) =>
            RealPath != null && VersionOf(RealPath, versionsDirectory) is UpdaemonVersion version ? new LinkedUpdaemon(version, RealPath) : null;

        /// <summary>
        /// Whether the command leads to a file through <paramref name="directory"/>: by a directory its link names,
        /// whatever that directory links to, or by where it ends. Removing the directory would leave the command
        /// leading nowhere.
        /// </summary>
        public bool LeadsThrough(string directory)
        {
            string? within = LibC.RealPath(directory);
            if (within == null || RealPath == null)
            {
                return false;
            }

            IEnumerable<string?> linkDirectories = DirectoriesOf(LinkTarget).Select(LibC.RealPath);
            return linkDirectories.Append(RealPath)
                .Any(path => path != null && (path == within || path.StartsWith(within + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
        }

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

        /// <summary>The directories <paramref name="path"/> is in, innermost first; none when it is null.</summary>
        private static IEnumerable<string> DirectoriesOf(string? path)
        {
            for (string? directory = Path.GetDirectoryName(path); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
            {
                yield return directory;
            }
        }
    }
}
