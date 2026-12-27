using Updaemon.IO;

namespace Updaemon.Configuration
{
    /// <summary>
    /// The file this updaemon process runs from. Self-update replaces only the scope's own updaemon,
    /// so it compares the two.
    /// </summary>
    public sealed record RunningExecutable(string Path)
    {
        public static RunningExecutable Current { get; } = new RunningExecutable(
            Environment.ProcessPath ?? throw new InvalidOperationException("Cannot tell which file this updaemon runs from."));

        /// <summary>
        /// Whether this is the file at <paramref name="realPath"/>, a path with every link followed, in its parent
        /// directories too, as realpath(3) gives it and as the running file's own path is followed; false when null.
        /// </summary>
        public bool Is(string? realPath) => realPath != null && realPath == LibC.RealPath(Path);
    }
}
