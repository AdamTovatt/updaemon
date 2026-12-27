namespace Updaemon.IO
{
    /// <summary>File operations .NET leaves a step short of what updaemon needs.</summary>
    public static class Files
    {
        /// <summary>Deletes the file if it is there. File.Delete throws when the file's directory is missing; this does not.</summary>
        public static void DeleteIfExists(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        /// <summary>Deletes the directory and everything in it, if it is there.</summary>
        public static void DeleteDirectoryIfExists(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }

        /// <summary>
        /// Creates <paramref name="directory"/> and whichever of its parents are missing, each readable and searchable
        /// by everyone whatever the umask, as <c>mkdir -p</c> under umask 022 makes them. A directory already there is
        /// left as it is.
        /// </summary>
        public static void CreateDirectoryOthersCanEnter(string directory)
        {
            Stack<string> missing = new Stack<string>();
            for (string? path = Path.GetFullPath(directory); path != null && !Directory.Exists(path); path = Path.GetDirectoryName(path))
            {
                missing.Push(path);
            }

            // Outermost first, so each is created in one already open to everyone, or one that was there.
            foreach (string path in missing)
            {
                Directory.CreateDirectory(path);
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | Enterable);
            }
        }

        /// <summary>What everyone needs to enter a directory, or to run a file: read, and search or execute.</summary>
        public const UnixFileMode Enterable =
            UnixFileMode.UserRead | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        /// <summary>
        /// Runs <paramref name="delete"/> as a best effort, for a leftover that does no harm and that a later run
        /// replaces or deletes: what is not empty, not ours to delete or on a failing disk stays.
        /// </summary>
        public static void TryDelete(Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for a later run, as above.
            }
        }
    }
}
