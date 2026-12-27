using Updaemon.Configuration;
using Updaemon.IO;
using Updaemon.Services;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Services
{
    /// <summary>
    /// What updaemon creates for the first time under root's umask set strict, as on a Mac where <c>/usr/local/opt</c>
    /// is missing: other users run what it installs, through the directories it created.
    /// </summary>
    [Collection(SetsTheUmask.Name)]
    public class StrictUmaskTests
    {
        private const UnixFileMode Strict =
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        private static UpdaemonScope MacSystemScope(string root) => TestScope.Under(root, UpdaemonScope.ForSystem(new HostPlatform(true, "osx-arm64"), null));

        /// <summary>Each directory <paramref name="directory"/> is in, itself included, up to <paramref name="root"/>, which is not.</summary>
        private static IEnumerable<string> Upto(string root, string directory)
        {
            for (string path = directory; path != root; path = Path.GetDirectoryName(path)!)
            {
                yield return path;
            }
        }

        [Fact]
        public async Task ScopeLock_AcquireAsync_LetsEveryoneEnterTheDirectoriesItCreates()
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                UpdaemonScope scope = MacSystemScope(temp.TempDirectory);
                // One there already keeps its mode.
                string usr = Path.Join(temp.TempDirectory, "usr");
                Directory.CreateDirectory(usr);
                File.SetUnixFileMode(usr, OwnerOnly);

                using (Umask.Set(Strict))
                {
                    (await new ScopeLock(scope, new MockOutputWriter()).AcquireAsync()).Dispose();
                }

                IEnumerable<string> created = scope.WritableDirectories.SelectMany(directory => Upto(temp.TempDirectory, directory)).Distinct().Where(path => path != usr);
                Assert.All(created, path => Assert.Equal(AtomicFile.Executable, File.GetUnixFileMode(path)));
                Assert.Equal(OwnerOnly, File.GetUnixFileMode(usr));
            }
        }

        [Fact]
        public async Task UpdaemonVersionStore_PlaceCopyAsync_LetsEveryoneEnterTheDirectoriesItCreates()
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                UpdaemonScope scope = MacSystemScope(temp.TempDirectory);
                UpdaemonVersion version = AppHarness.RunningVersion;
                string source = AppHarness.WriteDownload(temp.TempDirectory, version);

                using (Umask.Set(Strict))
                {
                    await new UpdaemonVersionStore(scope, new SymlinkManager(), new FilePermissionManager(new MockOutputWriter())).PlaceCopyAsync(version, source);
                }

                IEnumerable<string> created = Upto(temp.TempDirectory, Path.GetDirectoryName(scope.GetUpdaemonBinaryPath(version))!).Union(Upto(temp.TempDirectory, scope.BinDirectory));
                Assert.All(created, path => Assert.Equal(AtomicFile.Executable, File.GetUnixFileMode(path)));
            }
        }
    }
}
