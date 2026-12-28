using System.Diagnostics;
using System.Text.RegularExpressions;
using Updaemon.Commands;
using Updaemon.Configuration;
using Updaemon.IO;
using Updaemon.Models;
using Updaemon.Tests.Helpers;

namespace Updaemon.Tests.Scripts
{
    /// <summary>install.sh, run against a fake release on a machine each test picks.</summary>
    [Collection(RunsFreshScripts.Name)]
    public class InstallScriptTests
    {
        private static readonly UpdaemonVersion Latest = UpdaemonVersion.Of(1, 2, 0);

        /// <summary>The platform most tests run on, and the build install.sh picks for it.</summary>
        private const string Os = "Linux";
        private const string Machine = "aarch64";
        private const string Platform = "linux-arm64";

        /// <summary>The build's smoke run.</summary>
        private const string VersionRun = UpdaemonVersion.Flag;

        /// <summary>How install.sh turns the timer on, in the binary's own words.</summary>
        private const string TimerOn = $"{TimerCommand.CommandName} 1h {TimerCommand.KeepOption}";

        /// <summary>Release <see cref="Latest"/>, whose build for <see cref="Platform"/> is <paramref name="build"/>, by default one that runs.</summary>
        private static FakeUpdaemonRelease Release(InstallScript script, string? build = null) =>
            FakeUpdaemonRelease.Of(Latest, Platform, build ?? script.Build(Latest));

        /// <summary>
        /// install.sh exited <paramref name="exitCode"/>, printing nothing and saying only <paramref name="error"/>, ran the
        /// build only with <paramref name="commandsRun"/>, and left no temporary folder.
        /// </summary>
        private static void AssertEnded(InstallScript script, (int ExitCode, string Output, string Error) result, int exitCode, string error, params string[] commandsRun)
        {
            Assert.Equal((exitCode, string.Empty, error), result);
            Assert.Equal(commandsRun, script.CommandsRun());
            Assert.Empty(Directory.EnumerateFileSystemEntries(script.TempFolder));
        }

        /// <summary>install.sh refused (exit 1), saying only <paramref name="error"/>; see <see cref="AssertEnded"/>.</summary>
        private static void AssertRefused(InstallScript script, (int ExitCode, string Output, string Error) result, string error, params string[] commandsRun) =>
            AssertEnded(script, result, 1, error, commandsRun);

        /// <summary>
        /// install.sh ran the build through to the timer: verified first, as a build that fails its checksum is never run, then
        /// smoke-run, put in place and run to turn the timer on.
        /// </summary>
        private static void AssertInstalled(InstallScript script, (int ExitCode, string Output, string Error) result, int exitCode = 0, string error = "") =>
            AssertEnded(script, result, exitCode, error, VersionRun, SelfInstallCommand.CommandName, TimerOn);

        [SkippableTheory]
        [InlineData("Linux", "aarch64", "linux-arm64")]
        [InlineData("Linux", "arm64", "linux-arm64")]
        [InlineData("Linux", "x86_64", "linux-x64")]
        [InlineData("Darwin", "arm64", "osx-arm64")]
        public async Task Run_SupportedPlatform_InstallsTheVerifiedBuildThatRunsAndTurnsTheTimerOn(string os, string machine, string runtimeIdentifier)
        {
            using (InstallScript script = new InstallScript(os, machine))
            {
                script.SkipWithoutItsHashTool();

                (int, string, string) result = await script.RunAsync(FakeUpdaemonRelease.Of(Latest, runtimeIdentifier, script.Build(Latest)));

                AssertInstalled(script, result);
            }
        }

        [Theory]
        [InlineData("Linux", "riscv64")]
        [InlineData("Darwin", "x86_64")]
        [InlineData("FreeBSD", "amd64")]
        public async Task Run_UnsupportedPlatform_SaysWhichAreSupported(string os, string machine)
        {
            using (InstallScript script = new InstallScript(os, machine))
            {
                (int, string, string) result = await script.RunAsync(Release(script));

                AssertRefused(script, result, $"Unsupported platform: {os} {machine}\nSupported: Linux (arm64, x64), macOS (Apple Silicon).\n");
            }
        }

        [Fact]
        public async Task Run_LatestReleaseCannotBeReached_StopsWithCurlsError()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                FakeUpdaemonRelease release = Release(script);
                release.Redirects.Remove(FakeUpdaemonRelease.LatestUrl);

                (int, string, string) result = await script.RunAsync(release);

                // curl's own exit code, through set -e.
                AssertEnded(script, result, 22, $"{InstallScript.CurlNotFound}\n");
            }
        }

        [Theory]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/v1.3")]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/v1.3.0.0")]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases")]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/nightly")]
        public async Task Run_LatestIsNotAThreeNumberTag_SaysWhereItLooked(string latest)
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                FakeUpdaemonRelease release = Release(script);
                release.Latest = latest;

                (int, string, string) result = await script.RunAsync(release);

                AssertRefused(script, result, $"Could not read the latest version from {latest}\n");
            }
        }

        [Fact]
        public async Task Run_ReleaseHasNoSha256Sums_InstallsNothing()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                FakeUpdaemonRelease release = Release(script);
                release.Content.Remove(release.SumsUrl);

                (int, string, string) result = await script.RunAsync(release);

                AssertRefused(script, result, $"{InstallScript.CurlNotFound}\nupdaemon 1.2.0 was not installed: its release has no SHA256SUMS to verify it against.\n");
            }
        }

        [Fact]
        public async Task Run_Sha256SumsHasNoLineForThisPlatform_InstallsNothing()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                FakeUpdaemonRelease release = Release(script);
                release.Unlist(Platform);

                (int, string, string) result = await script.RunAsync(release);

                AssertRefused(script, result, "updaemon 1.2.0 was not installed: SHA256SUMS has no line for Updaemon-linux-arm64.\n");
            }
        }

        [Fact]
        public async Task Run_BuildFailsToDownload_SaysWhereItLooked()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                FakeUpdaemonRelease release = Release(script);
                release.Content.Remove(release.BuildUrl(Platform));

                (int, string, string) result = await script.RunAsync(release);

                AssertRefused(script, result, $"{InstallScript.CurlNotFound}\nNo updaemon 1.2.0 build for linux-arm64 at {release.BuildUrl(Platform)}\n");
            }
        }

        [SkippableFact]
        public async Task Run_BuildDoesNotMatchItsSha256_NeverRunsIt()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                script.SkipWithoutItsHashTool();
                FakeUpdaemonRelease release = Release(script);
                // One that would run and install: only its checksum stops it.
                release.Content[release.BuildUrl(Platform)] = script.Build(Latest) + "# tampered\n";

                (int, string, string) result = await script.RunAsync(release);

                AssertRefused(script, result, "updaemon 1.2.0 was not installed: Updaemon-linux-arm64 does not match its SHA-256 in SHA256SUMS; the download is corrupt or was tampered with.\n");
            }
        }

        [SkippableFact]
        public async Task Run_BuildPrintsAnotherVersion_SaysWhatItPrinted()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                script.SkipWithoutItsHashTool();

                (int, string, string) result = await script.RunAsync(Release(script, script.Build(UpdaemonVersion.Of(1, 1, 0))));

                AssertRefused(script, result, "updaemon 1.2.0 did not run here: 'updaemon --version' printed '1.1.0'.\n", VersionRun);
            }
        }

        [SkippableFact]
        public async Task Run_BuildHangs_GivesUpAfterTenSeconds()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                script.SkipWithoutItsHashTool();
                Stopwatch stopwatch = Stopwatch.StartNew();

                // The timeout only stops a run that never ends; a watchdog much slower than ten seconds fails the range below.
                (int, string, string) result = await script.RunAsync(Release(script, script.Build(Latest, hangs: true)), timeout: TimeSpan.FromSeconds(30));

                Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(15));
                AssertRefused(script, result, "updaemon 1.2.0 did not run here: 'updaemon --version' printed ''.\n", VersionRun);
            }
        }

        [SkippableFact]
        public async Task Run_SelfInstallFails_NeverTurnsTheTimerOn()
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                script.SkipWithoutItsHashTool();

                (int, string, string) result = await script.RunAsync(Release(script, script.Build(Latest, new Dictionary<string, int> { [SelfInstallCommand.CommandName] = 1 })));

                AssertRefused(script, result, string.Empty, VersionRun, SelfInstallCommand.CommandName);
            }
        }

        /// <param name="exitCode">What the timer command exits with; install.sh exits 1 for any failure but the warning's.</param>
        [SkippableTheory]
        [InlineData(ServiceManagerUnreachableException.ExitCode, 0, "Warning: updaemon is installed, but the update timer is not on. Once the above is fixed, turn it on with 'updaemon timer 1h'.\n")]
        [InlineData(2, 1, "updaemon is installed, but the update timer was not turned on. Turn it on with 'updaemon timer 1h'.\n")]
        public async Task Run_TimerFails_SaysHowToTurnItOn(int exitCode, int expectedExitCode, string expectedError)
        {
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                script.SkipWithoutItsHashTool();

                (int, string, string) result = await script.RunAsync(Release(script, script.Build(Latest, new Dictionary<string, int> { [TimerCommand.CommandName] = exitCode })));

                AssertInstalled(script, result, expectedExitCode, expectedError);
            }
        }

        /// <summary>For real, on a noexec tmpfs. Needs root, to mount one.</summary>
        [SkippableFact]
        [Trait("Category", "Root")]
        public async Task Run_TempFolderCannotRunFiles_SaysToSetTmpdir()
        {
            Skip.IfNot(OperatingSystem.IsLinux(), "Only Linux mounts a tmpfs here.");
            Skip.If(LibC.EffectiveUserId() != 0, "Only root can mount a file system.");
            using (InstallScript script = new InstallScript(Os, Machine))
            {
                script.SkipWithoutItsHashTool();
                string noexec = script.CreateFolder("noexec");
                await RunAsync("mount", "-t", "tmpfs", "-o", "noexec", "tmpfs", noexec);
                try
                {
                    (int exitCode, string output, string error) = await script.RunAsync(Release(script), tempFolder: noexec);

                    Assert.Equal((1, string.Empty), (exitCode, output));
                    Assert.Matches(
                        "^" + Regex.Escape($"updaemon 1.2.0 was not installed: files in {noexec}/") + @"tmp\.[^/ ]+" +
                        Regex.Escape(" cannot be run. Set TMPDIR to a folder where they can, then run this again; through sudo, as 'sudo TMPDIR=<folder> bash'.\n") + "$",
                        error);
                    Assert.Empty(script.CommandsRun());
                    Assert.Empty(Directory.EnumerateFileSystemEntries(noexec));
                }
                finally
                {
                    await RunAsync("umount", noexec);
                }
            }
        }

        private static async Task RunAsync(string command, params string[] arguments)
        {
            using (Process process = Process.Start(command, arguments))
            {
                await process.WaitForExitAsync();
                Assert.Equal(0, process.ExitCode);
            }
        }
    }
}
