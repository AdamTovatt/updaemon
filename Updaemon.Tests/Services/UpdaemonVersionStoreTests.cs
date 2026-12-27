using Updaemon.Configuration;
using Updaemon.IO;
using Updaemon.Models;
using Updaemon.Services;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Services
{
    /// <summary>
    /// Putting updaemon's own versions in place, in temp scopes, from builds that are scripts.
    /// </summary>
    [Collection(RunsFreshScripts.Name)]
    public class UpdaemonVersionStoreTests
    {
        private static readonly UpdaemonVersion Running = AppHarness.RunningVersion;
        private static readonly UpdaemonVersion Next = UpdaemonVersion.Of(1, 1, 0);

        private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        /// <summary>
        /// A build outside the scope, as a download to a temp folder is, that prints <paramref name="printed"/>.
        /// Only its owner may run it: placing it lets everyone.
        /// </summary>
        private static string Build(string root, UpdaemonVersion printed)
        {
            string path = Path.Combine(root, "download", "updaemon");
            AppHarness.WriteUpdaemonBuild(path, printed);
            File.SetUnixFileMode(path, OwnerOnly);
            return path;
        }

        private static string Build(AppHarness h, UpdaemonVersion printed) => Build(h.Root, printed);

        private static IEnumerable<string> Kept(AppHarness h) =>
            Directory.GetFileSystemEntries(h.Scope.UpdaemonVersionsDirectory).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal);

        [Theory]
        [InlineData(true, false, "/opt/updaemon", "/usr/local/bin")]
        [InlineData(true, true, "/usr/local/opt/updaemon", "/usr/local/bin")]
        [InlineData(false, false, "/home/ada/.local/share/updaemon/apps/updaemon", "/home/ada/.local/bin")]
        [InlineData(false, true, "/Users/ada/Library/Application Support/updaemon/apps/updaemon", "/Users/ada/.local/bin")]
        public async Task PlaceCopyAsync_EachScopeAndPlatform_WritesTheBinaryAmongTheAppsAndLinksTheCommandToIt(bool isSystem, bool isMacOS, string versions, string bin)
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                HostPlatform platform = new HostPlatform(isMacOS, isMacOS ? "osx-arm64" : "linux-arm64");
                UpdaemonScope scope = TestScope.Under(
                    temp.TempDirectory,
                    isSystem ? UpdaemonScope.ForSystem(platform, null) : UpdaemonScope.ForUser(platform, 1000, "ada", isMacOS ? "/Users/ada" : "/home/ada", null, null));
                string source = Build(temp.TempDirectory, Next);

                // As root's umask can leave them, and with what else their modes allow, which stays.
                string directory = Path.Join(temp.TempDirectory, versions, "1.1.0");
                Directory.CreateDirectory(directory);
                File.SetUnixFileMode(Path.Join(temp.TempDirectory, versions), OwnerOnly);
                File.SetUnixFileMode(directory, OwnerOnly | UnixFileMode.GroupWrite);

                await new UpdaemonVersionStore(scope, new SymlinkManager(), new FilePermissionManager(new MockOutputWriter())).PlaceCopyAsync(Next, source);

                string binary = Path.Join(directory, "updaemon");
                Assert.Equal(File.ReadAllText(source), File.ReadAllText(binary));
                Assert.Equal(binary, File.ResolveLinkTarget(Path.Join(temp.TempDirectory, bin, "updaemon"), returnFinalTarget: false)?.FullName);
                Assert.Equal(new[] { binary }, Directory.GetFileSystemEntries(directory));
                Assert.Equal(AtomicFile.Executable, File.GetUnixFileMode(binary));
                Assert.Equal(AtomicFile.Executable | UnixFileMode.GroupWrite, File.GetUnixFileMode(directory));
                Assert.Equal(AtomicFile.Executable, File.GetUnixFileMode(Path.Join(temp.TempDirectory, versions)));
            }
        }

        [Fact]
        public async Task PlaceCopyAsync_ACopyOfTheVersionIsThere_ReplacesItWithANewFile()
        {
            using (AppHarness h = new AppHarness())
            {
                // As a move cut off before it linked the command leaves it.
                string binary = h.Scope.GetUpdaemonBinaryPath(Next);
                AppHarness.WriteUpdaemonBuild(binary, Next);
                string copy = await Inode.OfAsync(binary);
                string source = Build(h, Next);

                await h.VersionStore().PlaceCopyAsync(Next, source);

                Assert.Equal(binary, h.UpdaemonLinkTarget());
                Assert.NotEqual(copy, await Inode.OfAsync(binary));
                Assert.NotEqual(await Inode.OfAsync(source), await Inode.OfAsync(binary));
            }
        }

        [Fact]
        public async Task PlaceCopyAsync_AnotherVersionIsLinked_KeepsOnlyItAndTheNewOne()
        {
            using (AppHarness h = new AppHarness())
            {
                h.RunTheScopesOwnUpdaemon();
                Directory.CreateDirectory(Path.Combine(h.Scope.UpdaemonVersionsDirectory, "0.9.0"));
                // No placement makes what is not a version, so it is not updaemon's to delete.
                Directory.CreateDirectory(Path.Combine(h.Scope.UpdaemonVersionsDirectory, "notes"));

                await h.VersionStore().PlaceCopyAsync(Next, Build(h, Next));

                Assert.Equal(new[] { "1.0.0", "1.1.0", "notes" }, Kept(h));
                Assert.Equal(h.Scope.GetUpdaemonBinaryPath(Next), h.UpdaemonLinkTarget());
            }
        }

        public static TheoryData<string> IndirectLinks => new TheoryData<string> { "by another name for its directory", "through a second link" };

        [Theory]
        [MemberData(nameof(IndirectLinks))]
        public async Task PlaceCopyAsync_CommandLeadsToTheLinkedVersionIndirectly_StillKeepsIt(string how)
        {
            using (AppHarness h = new AppHarness())
            {
                // The scope's apps directory is a link, as /opt is to /var/opt on some systems.
                string realApps = Path.Combine(h.Root, "real-apps");
                Directory.CreateDirectory(realApps);
                Directory.CreateSymbolicLink(h.Scope.AppsDirectory, realApps);
                h.RunTheScopesOwnUpdaemon();
                File.Delete(h.Scope.UpdaemonCommandPath);
                if (how == "by another name for its directory")
                {
                    File.CreateSymbolicLink(h.Scope.UpdaemonCommandPath, Path.Combine(realApps, "updaemon", "1.0.0", "updaemon"));
                }
                else
                {
                    string second = Path.Combine(h.Root, "second-link");
                    File.CreateSymbolicLink(second, h.Scope.GetUpdaemonBinaryPath(Running));
                    File.CreateSymbolicLink(h.Scope.UpdaemonCommandPath, second);
                }

                Directory.CreateDirectory(Path.Combine(h.Scope.UpdaemonVersionsDirectory, "0.9.0"));

                await h.VersionStore().PlaceCopyAsync(Next, Build(h, Next));

                Assert.Equal(new[] { "1.0.0", "1.1.0" }, Kept(h));
            }
        }

        [Fact]
        public async Task PlaceCopyAsync_TheLinkedVersionAgain_KeepsOnlyIt()
        {
            // As when updaemon is installed again at the version it already is.
            using (AppHarness h = new AppHarness())
            {
                h.RunTheScopesOwnUpdaemon();
                string linked = await Inode.OfAsync(h.Scope.GetUpdaemonBinaryPath(Running));
                Directory.CreateDirectory(Path.Combine(h.Scope.UpdaemonVersionsDirectory, "0.9.0"));

                await h.VersionStore().PlaceCopyAsync(Running, Build(h, Running));

                Assert.Equal(new[] { "1.0.0" }, Kept(h));
                Assert.NotEqual(linked, await Inode.OfAsync(h.Scope.GetUpdaemonBinaryPath(Running)));
                Assert.Equal(h.Scope.GetUpdaemonBinaryPath(Running), h.UpdaemonLinkTarget());
            }
        }

        [Fact]
        public async Task PlaceCopyAsync_CommandIsAPlainFile_ReplacesItWithTheLinkAndKeepsOnlyTheNewVersion()
        {
            using (AppHarness h = new AppHarness())
            {
                // As updaemon 0.x's install.sh left it.
                Directory.CreateDirectory(h.Scope.BinDirectory);
                File.WriteAllText(h.Scope.UpdaemonCommandPath, "0.x");
                Directory.CreateDirectory(Path.Combine(h.Scope.UpdaemonVersionsDirectory, "0.9.0"));

                await h.VersionStore().PlaceCopyAsync(Next, Build(h, Next));

                Assert.Equal(h.Scope.GetUpdaemonBinaryPath(Next), h.UpdaemonLinkTarget());
                Assert.Equal(new[] { "1.1.0" }, Kept(h));
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PlaceAsync_WriteFails_LeavesEverythingAsItWas(bool overTheLinkedVersion)
        {
            using (AppHarness h = new AppHarness())
            {
                h.RunTheScopesOwnUpdaemon();
                IReadOnlyList<string> before = h.Snapshot();

                IOException failure = await Assert.ThrowsAsync<IOException>(() => h.VersionStore().PlaceAsync(
                    overTheLinkedVersion ? Running : Next,
                    (path, _) =>
                    {
                        // As a download cut short: part of the file is already there.
                        File.WriteAllText(path, "part");
                        throw new IOException("No space left on device");
                    }));

                Assert.Equal("No space left on device", failure.Message);
                h.AssertUnchangedSince(before);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PlaceCopyAsync_BuildRunsAsAnotherVersion_LeavesEverythingAsItWas(bool overTheLinkedVersion)
        {
            using (AppHarness h = new AppHarness())
            {
                h.RunTheScopesOwnUpdaemon();
                UpdaemonVersion version = overTheLinkedVersion ? Running : Next;
                string source = Build(h, UpdaemonVersion.Of(1, 0, 9));
                IReadOnlyList<string> before = h.Snapshot();

                UnrunnableBuildException failure = await Assert.ThrowsAsync<UnrunnableBuildException>(() => h.VersionStore().PlaceCopyAsync(version, source));

                Assert.Equal($"'updaemon --version' exited 0 printing '1.0.9' instead of '{version}'", failure.Message);
                // The copy that runs, which the command leads to, is never replaced by one that does not.
                h.AssertUnchangedSince(before);
            }
        }

        [Fact]
        public async Task PlaceCopyAsync_WhatAKilledPlacementLeft_IsReplaced()
        {
            using (AppHarness h = new AppHarness())
            {
                string binary = h.Scope.GetUpdaemonBinaryPath(Next);
                Directory.CreateDirectory(Path.GetDirectoryName(binary)!);
                File.WriteAllText(binary + ".partial", "part");

                await h.VersionStore().PlaceCopyAsync(Next, Build(h, Next));

                Assert.Equal(new[] { binary }, Directory.GetFileSystemEntries(Path.GetDirectoryName(binary)!));
                Assert.Equal($"#!/bin/sh\necho {Next}\n", File.ReadAllText(binary));
            }
        }

        [SkippableTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task PlaceCopyAsync_CommandCannotBeLinked_LeavesItLeadingWhereItDid(bool theLinkedVersion)
        {
            Unwritable.SkipUnderRoot();
            using (AppHarness h = new AppHarness())
            {
                h.RunTheScopesOwnUpdaemon();
                UpdaemonVersion version = theLinkedVersion ? Running : Next;
                string source = Build(h, version);

                using (Unwritable.Make(h.Scope.BinDirectory))
                {
                    await Assert.ThrowsAsync<IOException>(() => h.VersionStore().PlaceCopyAsync(version, source));
                }

                Assert.Equal(h.Scope.GetUpdaemonBinaryPath(Running), h.UpdaemonLinkTarget());
                // A version never linked leaves no copy; the one the command leads to stays, with the new build that ran.
                Assert.Equal(new[] { "1.0.0" }, Kept(h));
            }
        }
    }
}
