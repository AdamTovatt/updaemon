namespace Updaemon.Tests.Helpers
{
    /// <summary>The repository these tests are built from.</summary>
    public static class Repository
    {
        /// <summary>The path of <paramref name="name"/> in the repository's root, found above the test binaries.</summary>
        public static string PathOf(string name)
        {
            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Updaemon.sln")))
            {
                directory = directory.Parent;
            }

            return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("Updaemon.sln was not found above the test binaries."), name);
        }
    }
}
