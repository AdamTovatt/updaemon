using Updaemon.Configuration;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Configuration
{
    /// <summary>
    /// Whether the running file is the one the scope's <c>updaemon</c> command leads to, as self-update asks: the
    /// running file is given fully resolved, as the OS reports it; the command may lead to it through links.
    /// </summary>
    public class RunningExecutableTests : IDisposable
    {
        private readonly TempFileHelper _temp = new TempFileHelper();
        private readonly UpdaemonScope _scope;
        private readonly string _binary;

        public RunningExecutableTests()
        {
            _scope = TestScope.Create(_temp.TempDirectory);
            _binary = _temp.CreateTempFile("real/versions/1.0.0/updaemon", "");
        }

        public void Dispose() => _temp.Dispose();

        private string Link(string relativePath, string target)
        {
            string path = _temp.GetFullPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.CreateSymbolicLink(path, target);
            return path;
        }

        private void LinkCommand(string target) => Link(Path.GetRelativePath(_temp.TempDirectory, _scope.UpdaemonCommandPath), target);

        private async Task<bool> IsWhereTheCommandLeadsAsync(RunningExecutable running) =>
            running.Is((await AppHarness.VersionStoreFor(_scope, new MockOutputWriter()).ReadCommandTargetAsync()).RealPath);

        private Task<bool> RunningLeadsAsync() => IsWhereTheCommandLeadsAsync(new RunningExecutable(_binary));

        [Fact]
        public async Task Is_LinkToTheFile_IsTrue()
        {
            LinkCommand(_binary);

            Assert.True(await RunningLeadsAsync());
        }

        [Fact]
        public async Task Is_ChainOfLinks_IsTrue()
        {
            LinkCommand(Link("bin/first", _binary));

            Assert.True(await RunningLeadsAsync());
        }

        [Fact]
        public async Task Is_TheCommandItself_IsTrue()
        {
            string command = _temp.CreateTempFile(Path.GetRelativePath(_temp.TempDirectory, _scope.UpdaemonCommandPath), "");

            Assert.True(await IsWhereTheCommandLeadsAsync(new RunningExecutable(command)));
        }

        [Fact]
        public async Task Is_LinkThroughALinkedDirectory_IsTrue()
        {
            // As when the scope root is given through a link, such as a linked /home.
            string linkedRoot = Link("alias", _temp.GetFullPath("real"));
            LinkCommand(Path.Combine(linkedRoot, "versions", "1.0.0", "updaemon"));

            Assert.True(await RunningLeadsAsync());
        }

        [Fact]
        public async Task Is_MissingCommand_IsFalse()
        {
            Assert.False(await RunningLeadsAsync());
        }

        [Fact]
        public async Task Is_AnotherFile_IsFalse()
        {
            _temp.CreateTempFile(Path.GetRelativePath(_temp.TempDirectory, _scope.UpdaemonCommandPath), "");

            Assert.False(await RunningLeadsAsync());
        }
    }
}
