using Updaemon.IO;

namespace Updaemon.Configuration
{
    /// <summary>How updaemon creates the directories of a scope.</summary>
    public static class ScopeDirectories
    {
        /// <summary>
        /// Creates <paramref name="directory"/> and whichever of its parents are missing. In the system scope everyone
        /// may read and search each one it creates, whatever root's umask, as other users run the system's apps and
        /// updaemon itself through them. Nobody else needs into a user's scope, so there the umask decides. A
        /// directory already there is left as it is.
        /// </summary>
        public static void CreateDirectory(this UpdaemonScope scope, string directory)
        {
            if (scope.IsSystem)
            {
                Files.CreateDirectoryOthersCanEnter(directory);
            }
            else
            {
                Directory.CreateDirectory(directory);
            }
        }
    }
}
