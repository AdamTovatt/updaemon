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
