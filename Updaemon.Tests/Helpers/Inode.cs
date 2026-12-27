using Updaemon.Services;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// A file's inode number, read with stat(1). A file renamed keeps its inode, and with it the SELinux label
    /// of the directory it was created in; a file written anew gets another.
    /// </summary>
    public static class Inode
    {
        public static async Task<string> OfAsync(string path)
        {
            string[] format = OperatingSystem.IsMacOS() ? new[] { "-f", "%i" } : new[] { "-c", "%i" };
            ProcessRunner.Result stat = await ProcessRunner.RunAndCheckAsync("stat", [.. format, path], CancellationToken.None);
            return stat.StdOut.Trim();
        }
    }
}
