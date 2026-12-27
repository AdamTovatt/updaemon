using Updaemon.Interfaces;

namespace Updaemon.Commands
{
    /// <summary>
    /// The hint <c>install</c> of an app with a command and <c>self-install</c> give when the directory the command
    /// is linked in is not on <c>PATH</c>.
    /// </summary>
    internal static class PathHint
    {
        /// <summary>
        /// Writes the hint unless <paramref name="searchPath"/>, a list of directories as <c>PATH</c> holds them, lists
        /// <paramref name="directory"/>, with or without a slash at its end.
        /// </summary>
        public static void WriteIfNeeded(IOutputWriter outputWriter, string? searchPath, string directory, string command)
        {
            bool listed = searchPath != null && searchPath.Split(Path.PathSeparator).Any(entry => entry.TrimEnd('/') == directory.TrimEnd('/'));
            if (!listed)
            {
                outputWriter.WriteLine($"Add {directory} to your PATH to run '{command}'.");
            }
        }
    }
}
