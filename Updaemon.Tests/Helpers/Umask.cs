using System.Runtime.InteropServices;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// Sets the process's umask until disposed, as root's may be set stricter than usual. It applies to every thread,
    /// so the tests using it are in <see cref="SetsTheUmask"/>.
    /// </summary>
    public static class Umask
    {
        /// <summary>The permissions taken off every file and directory created until disposed.</summary>
        public static IDisposable Set(UnixFileMode masked)
        {
            // mode_t is 16 bits on macOS: only the permission bits of what comes back are the umask's.
            uint before = umask((uint)masked) & 0x1FF;
            return new OnDispose(() => umask(before));
        }

        [DllImport("libc", SetLastError = false)]
        private static extern uint umask(uint mask);
    }

    /// <summary>For tests that set the umask: alone, as what another test creates meanwhile would get it.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class SetsTheUmask
    {
        public const string Name = "Sets the umask";
    }
}
