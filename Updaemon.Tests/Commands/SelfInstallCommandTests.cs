using Updaemon.Commands;
using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Commands
{
    /// <summary>
    /// 'self-install' run from a build outside a temp scope, as install.sh runs the one it downloaded.
    /// </summary>
    [Collection(RunsFreshScripts.Name)]
    public class SelfInstallCommandTests
    {
        private static readonly UpdaemonVersion Running = AppHarness.RunningVersion;

        private static SelfInstallCommand SelfInstall(AppHarness h) => SelfInstall(h, h.Scope.BinDirectory);

        private static SelfInstallCommand SelfInstall(AppHarness h, string? searchPath) =>
            new SelfInstallCommand(h.VersionStore(), h.Output, h.Scope, Running, h.Executable) { SearchPath = searchPath };

        private static string Installed(AppHarness h) => $"Installed updaemon {Running} at {h.Scope.UpdaemonCommandPath}.";

        [Fact]
        public async Task Execute_PutsTheRunningUpdaemonInPlaceAtItsVersion()
        {
            using (AppHarness h = new AppHarness())
            {
                string download = h.RunFromADownload(Running);

                Assert.Equal(0, await SelfInstall(h).ExecuteAsync(Array.Empty<string>()));

                Assert.Equal(h.Scope.GetUpdaemonBinaryPath(Running), h.UpdaemonLinkTarget());
                Assert.Equal(File.ReadAllText(download), File.ReadAllText(h.Scope.GetUpdaemonBinaryPath(Running)));
                Assert.Equal(new[] { Installed(h) }, h.Output.Messages);
            }
        }

        [Fact]
        public async Task Execute_RunAgainWithAnotherVersionLinked_KeepsThatVersionForGoingBack()
        {
            using (AppHarness h = new AppHarness())
            {
                UpdaemonVersion older = UpdaemonVersion.Of(0, 9, 0);
                AppHarness.WriteUpdaemonBuild(h.Scope.GetUpdaemonBinaryPath(older), older);
                h.LinkUpdaemonCommand(h.Scope.GetUpdaemonBinaryPath(older));
                h.RunFromADownload(Running);

                Assert.Equal(0, await SelfInstall(h).ExecuteAsync(Array.Empty<string>()));
                Assert.Equal(0, await SelfInstall(h).ExecuteAsync(Array.Empty<string>()));

                Assert.Equal(new[] { older.ToString(), Running.ToString() }, h.KeptUpdaemonVersions());
            }
        }

        public static TheoryData<bool, string, bool> SearchPaths => new TheoryData<bool, string, bool>
        {
            { false, "without it", true },
            { false, "unset", true },
            { false, "with it", false },
            { false, "with it ending in a slash", false },
            { true, "without it", false },
        };

        [Theory]
        [MemberData(nameof(SearchPaths))]
        public async Task Execute_SaysToAddTheCommandsDirectoryToPathOnlyForAUserWithoutIt(bool isSystem, string searchPath, bool hinted)
        {
            using (AppHarness h = new AppHarness(isSystem))
            {
                h.RunFromADownload(Running);
                string? path = searchPath switch
                {
                    "without it" => string.Join(Path.PathSeparator, "/usr/bin", h.Scope.BinDirectory + "-not"),
                    "with it" => string.Join(Path.PathSeparator, "/usr/bin", h.Scope.BinDirectory),
                    "with it ending in a slash" => string.Join(Path.PathSeparator, "/usr/bin", h.Scope.BinDirectory + "/"),
                    _ => null,
                };

                Assert.Equal(0, await SelfInstall(h, path).ExecuteAsync(Array.Empty<string>()));

                string[] hint = { $"Add {h.Scope.BinDirectory} to your PATH to run 'updaemon'." };
                Assert.Equal([Installed(h), .. hinted ? hint : []], h.Output.Messages);
            }
        }

        [Fact]
        public async Task Execute_BuildDoesNotRunAsItsVersion_InstallsNothing()
        {
            using (AppHarness h = new AppHarness())
            {
                h.RunFromADownload(UpdaemonVersion.Of(1, 0, 9));
                // As /opt is there before updaemon is.
                Directory.CreateDirectory(h.Scope.AppsDirectory);
                IReadOnlyList<string> before = h.Snapshot();

                Assert.Equal(1, await SelfInstall(h).ExecuteAsync(Array.Empty<string>()));

                h.AssertUnchangedSince(before);
                Assert.Equal(new[] { $"Error: updaemon {Running} was not installed: 'updaemon --version' exited 0 printing '1.0.9' instead of '{Running}'." }, h.Output.Errors);
            }
        }

        [SkippableFact]
        public async Task Execute_CommandCannotBeLinked_InstallsNothing()
        {
            Unwritable.SkipUnderRoot();
            using (AppHarness h = new AppHarness())
            {
                h.RunFromADownload(Running);
                Directory.CreateDirectory(h.Scope.AppsDirectory);
                Directory.CreateDirectory(h.Scope.BinDirectory);
                IReadOnlyList<string> before = h.Snapshot();

                using (Unwritable.Make(h.Scope.BinDirectory))
                {
                    Assert.Equal(1, await SelfInstall(h).ExecuteAsync(Array.Empty<string>()));
                }

                h.AssertUnchangedSince(before);
                string error = Assert.Single(h.Output.Errors);
                Assert.StartsWith($"Error: updaemon {Running} was not installed: Could not point '{h.Scope.UpdaemonCommandPath}' at ", error);
                Assert.Empty(h.Output.Messages);
            }
        }

        [Theory]
        [InlineData(new[] { "--force" }, "Error: Unknown option '--force'.")]
        [InlineData(new[] { "1.0.0" }, "Usage: updaemon self-install")]
        public async Task Execute_Arguments_AreRefusedWithoutInstalling(string[] args, string expected)
        {
            using (AppHarness h = new AppHarness())
            {
                h.RunFromADownload(Running);
                IReadOnlyList<string> before = h.Snapshot();

                Assert.Equal(1, await SelfInstall(h).ExecuteAsync(args));

                h.AssertUnchangedSince(before);
                Assert.Equal(new[] { expected }, h.Output.Errors);
            }
        }

        [Fact]
        public async Task ExecuteThroughTheGate_OverAZeroXSetup_InstallsBeforeAnythingIsConverted()
        {
            // install.sh over updaemon 0.x: the 0.x setup is converted by the command it runs next, from the new updaemon.
            using (AppHarness h = new AppHarness(isSystem: true))
            {
                ZeroXLayout.Write(h);
                File.WriteAllText(h.Scope.UpdaemonCommandPath, "updaemon 0.x");
                string zeroXConfig = File.ReadAllText(h.Scope.ConfigFilePath);
                h.RunFromADownload(Running);
                MockCommandFactory factory = new MockCommandFactory();
                factory.RegisterCommand("self-install", SelfInstall(h));
                LayoutUpgrades upgrades = new LayoutUpgrades(h.Converter(), h.VersionsMove());
                Assert.True(upgrades.AnyPending());

                int exitCode = await new CommandExecutor(factory, h.Output, new MockRunLock(), Running, upgrades, h.Scope).ExecuteAsync(new[] { "self-install" });

                Assert.Equal(0, exitCode);
                Assert.Equal(h.Scope.GetUpdaemonBinaryPath(Running), h.UpdaemonLinkTarget());
                Assert.Equal(zeroXConfig, File.ReadAllText(h.Scope.ConfigFilePath));
                Assert.Equal(new[] { h.Scope.Announcement, Installed(h) }, h.Output.Messages);
            }
        }
    }
}
