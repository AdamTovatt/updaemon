using Updaemon.Commands;
using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Conversion
{
    /// <summary>
    /// Moving updaemon's own versions out of the scope root, where updaemon 1.3.0 and earlier kept them, in a temp
    /// scope whose builds are scripts.
    /// </summary>
    [Collection(RunsFreshScripts.Name)]
    public class UpdaemonVersionsMoveTests
    {
        private static readonly UpdaemonVersion Older = UpdaemonVersion.Of(1, 2, 0);
        private static readonly UpdaemonVersion Linked = UpdaemonVersion.Of(1, 3, 0);
        private static readonly UpdaemonVersion Latest = UpdaemonVersion.Of(1, 4, 0);

        private static string Former(AppHarness h) => h.Scope.FormerUpdaemonVersionsDirectory;

        private static string FormerBinary(AppHarness h, UpdaemonVersion version) => Path.Combine(Former(h), version.ToString(), UpdaemonScope.UpdaemonBinaryName);

        private static string NewBinary(AppHarness h, UpdaemonVersion version) => h.Scope.GetUpdaemonBinaryPath(version);

        private static string Script(UpdaemonVersion version) => AppHarness.UpdaemonBuildScript(version);

        private static string Moved(AppHarness h) => $"Moved updaemon {Linked} to {h.Scope.UpdaemonVersionsDirectory} and removed {Former(h)}.";

        private static string Removed(AppHarness h) =>
            $"Removed {Former(h)}, which {h.Scope.UpdaemonCommandPath} does not lead into; updaemon keeps its versions in {h.Scope.UpdaemonVersionsDirectory}.";

        private static string NothingToMove(AppHarness h) => $"updaemon's own versions are in {h.Scope.UpdaemonVersionsDirectory}; there is nothing to move.";

        /// <summary>What the snapshot <paramref name="before"/> holds outside the former directory.</summary>
        private static IEnumerable<string> WithoutFormer(AppHarness h, IReadOnlyList<string> before) =>
            before.Where(entry => !entry.StartsWith(Former(h), StringComparison.Ordinal));

        /// <summary>
        /// As updaemon 1.3.0 left a scope it self-updated in: 1.2.0 and 1.3.0 kept in the scope root, the command
        /// linked to 1.3.0.
        /// </summary>
        /// <param name="rootIsALink">The scope's root is a link to <c>real-root</c> beside it.</param>
        private static AppHarness FormerInstall(bool rootIsALink = false)
        {
            AppHarness h = new AppHarness();
            if (rootIsALink)
            {
                string realRoot = Path.Combine(h.Root, "real-root");
                Directory.CreateDirectory(realRoot);
                Directory.CreateSymbolicLink(h.Scope.RootDirectory, realRoot);
            }

            AppHarness.WriteUpdaemonBuild(FormerBinary(h, Older), Older);
            AppHarness.WriteUpdaemonBuild(FormerBinary(h, Linked), Linked);
            h.LinkUpdaemonCommand(FormerBinary(h, Linked));
            return h;
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RunAsync_CommandLeadsIntoTheFormerDirectory_WritesThatVersionAnewAmongTheAppsAndRemovesTheFormer(bool aCopyIsThere)
        {
            using (AppHarness h = FormerInstall())
            {
                // As a move cut off before it linked the command leaves it.
                string? copy = null;
                if (aCopyIsThere)
                {
                    AppHarness.WriteUpdaemonBuild(NewBinary(h, Linked), Linked);
                    copy = await Inode.OfAsync(NewBinary(h, Linked));
                }

                string linked = await Inode.OfAsync(FormerBinary(h, Linked));

                Assert.True(h.VersionsMove().IsPending());
                Assert.True(await h.VersionsMove().RunAsync(dryRun: false));

                Assert.Equal(Script(Linked), File.ReadAllText(NewBinary(h, Linked)));
                Assert.Equal(NewBinary(h, Linked), h.UpdaemonLinkTarget());
                Assert.NotEqual(linked, await Inode.OfAsync(NewBinary(h, Linked)));
                if (copy != null)
                {
                    Assert.NotEqual(copy, await Inode.OfAsync(NewBinary(h, Linked)));
                }

                Assert.False(Directory.Exists(Former(h)));
                Assert.Equal(new[] { "1.3.0" }, h.KeptUpdaemonVersions());
                Assert.Equal(new[] { Moved(h) }, h.Output.Messages);
                Assert.False(h.VersionsMove().IsPending());
            }
        }

        public static TheoryData<string> IndirectLinks => new TheoryData<string>
        {
            "by another name for its directory", "through a second link", "by a relative link",
        };

        [Theory]
        [MemberData(nameof(IndirectLinks))]
        public async Task RunAsync_CommandLeadsIntoTheFormerDirectoryIndirectly_MovesThatVersion(string how)
        {
            // The scope's root is a link, as when /var/lib/updaemon is one to another disk.
            using (AppHarness h = FormerInstall(rootIsALink: true))
            {
                File.Delete(h.Scope.UpdaemonCommandPath);
                switch (how)
                {
                    case "by another name for its directory":
                        h.LinkUpdaemonCommand(Path.Combine(h.Root, "real-root", "versions", "1.3.0", "updaemon"));
                        break;
                    case "through a second link":
                        string second = Path.Combine(h.Root, "second-link");
                        File.CreateSymbolicLink(second, FormerBinary(h, Linked));
                        h.LinkUpdaemonCommand(second);
                        break;
                    case "by a relative link":
                        h.LinkUpdaemonCommand(Path.GetRelativePath(h.Scope.BinDirectory, FormerBinary(h, Linked)));
                        break;
                    default:
                        throw new ArgumentException($"No such link: {how}", nameof(how));
                }

                Assert.True(await h.VersionsMove().RunAsync(dryRun: false));

                Assert.Equal(NewBinary(h, Linked), h.UpdaemonLinkTarget());
                Assert.False(Directory.Exists(Former(h)));
                Assert.Equal(new[] { Moved(h) }, h.Output.Messages);
            }
        }

        [Fact]
        public async Task RunAsync_CommandLeadsIntoTheNewDirectory_RemovesTheFormerOnly()
        {
            using (AppHarness h = FormerInstall())
            {
                // As a move cut off after it linked the command leaves it, or a version put in place since.
                AppHarness.WriteUpdaemonBuild(NewBinary(h, Latest), Latest);
                File.Delete(h.Scope.UpdaemonCommandPath);
                h.LinkUpdaemonCommand(NewBinary(h, Latest));
                IReadOnlyList<string> before = h.Snapshot();

                Assert.True(await h.VersionsMove().RunAsync(dryRun: false));

                Assert.Equal(WithoutFormer(h, before), h.Snapshot());
                Assert.Equal(new[] { Removed(h) }, h.Output.Messages);
            }
        }

        [Fact]
        public async Task RunAsync_RunByAnotherUpdaemon_MovesTheVersionTheCommandLeadsTo()
        {
            using (AppHarness h = FormerInstall())
            {
                // Run from a build outside the scope, of another version, as a download or a dev build is.
                string running = h.RunFromADownload(AppHarness.RunningVersion);

                Assert.True(await h.VersionsMove().RunAsync(dryRun: false));

                Assert.Equal(NewBinary(h, Linked), h.UpdaemonLinkTarget());
                Assert.Equal(Script(Linked), File.ReadAllText(NewBinary(h, Linked)));
                Assert.Equal(new[] { "1.3.0" }, h.KeptUpdaemonVersions());
                Assert.Equal(Script(AppHarness.RunningVersion), File.ReadAllText(running));
            }
        }

        public static TheoryData<string> CommandsLeadingNowhereInTheFormerDirectory => new TheoryData<string>
        {
            "missing", "plain file", "dangling into a version that is gone", "dangling elsewhere", "elsewhere",
        };

        [Theory]
        [MemberData(nameof(CommandsLeadingNowhereInTheFormerDirectory))]
        public async Task RunAsync_CommandLeadsNowhereInTheFormerDirectory_RemovesItAndLeavesTheCommand(string command)
        {
            using (AppHarness h = FormerInstall())
            {
                File.Delete(h.Scope.UpdaemonCommandPath);
                switch (command)
                {
                    case "missing":
                        break;
                    case "plain file":
                        File.WriteAllText(h.Scope.UpdaemonCommandPath, "updaemon 0.x");
                        break;
                    case "dangling into a version that is gone":
                        h.LinkUpdaemonCommand(FormerBinary(h, UpdaemonVersion.Of(1, 1, 0)));
                        break;
                    case "dangling elsewhere":
                        h.LinkUpdaemonCommand(Path.Combine(h.Root, "gone", "updaemon"));
                        break;
                    case "elsewhere":
                        // A dev build linked by hand.
                        string build = Path.Combine(h.Root, "dev", "1.3.0", "updaemon");
                        AppHarness.WriteUpdaemonBuild(build, Linked);
                        h.LinkUpdaemonCommand(build);
                        break;
                    default:
                        throw new ArgumentException($"No such command: {command}", nameof(command));
                }

                IReadOnlyList<string> before = h.Snapshot();

                Assert.True(await h.VersionsMove().RunAsync(dryRun: false));

                Assert.Equal(WithoutFormer(h, before), h.Snapshot());
                Assert.Equal(new[] { Removed(h) }, h.Output.Messages);
                Assert.False(h.VersionsMove().IsPending());
            }
        }

        private static readonly string[] OtherShapes =
        {
            "not a version", "not named updaemon", "through a link outside it", "through a link in it to a build elsewhere",
            "through a relative link in it to a build elsewhere", "through a version directory that is a link elsewhere",
        };

        public static TheoryData<string, bool> CommandsLeadingIntoTheFormerDirectoryInAnotherShape()
        {
            TheoryData<string, bool> data = new TheoryData<string, bool>();
            foreach (string shape in OtherShapes)
            {
                data.Add(shape, true);
                data.Add(shape, false);
            }

            return data;
        }

        [Theory]
        [MemberData(nameof(CommandsLeadingIntoTheFormerDirectoryInAnotherShape))]
        public async Task RunAsync_CommandLeadsIntoTheFormerDirectoryInAnotherShape_KeepsItAndWarns(string shape, bool dryRun)
        {
            using (AppHarness h = FormerInstall())
            {
                string Build(string path)
                {
                    AppHarness.WriteUpdaemonBuild(path, Linked);
                    return path;
                }

                // Linked by hand: removing the directory would leave the command leading nowhere.
                File.Delete(h.Scope.UpdaemonCommandPath);
                string dev = Path.Combine(h.Root, "dev");
                string linkedDirectory = Path.GetDirectoryName(FormerBinary(h, Linked))!;
                switch (shape)
                {
                    case "not a version":
                        h.LinkUpdaemonCommand(Build(Path.Combine(Former(h), "1.3.0-dev", "updaemon")));
                        break;
                    case "not named updaemon":
                        h.LinkUpdaemonCommand(Build(Path.Combine(linkedDirectory, "updaemon-dev")));
                        break;
                    case "through a link outside it":
                        string hop = Path.Combine(h.Root, "hop");
                        File.CreateSymbolicLink(hop, Build(Path.Combine(Former(h), "1.3.0-dev", "updaemon")));
                        h.LinkUpdaemonCommand(hop);
                        break;
                    case "through a link in it to a build elsewhere":
                        File.Delete(FormerBinary(h, Linked));
                        File.CreateSymbolicLink(FormerBinary(h, Linked), Build(Path.Combine(dev, "updaemon")));
                        h.LinkUpdaemonCommand(FormerBinary(h, Linked));
                        break;
                    case "through a relative link in it to a build elsewhere":
                        File.Delete(FormerBinary(h, Linked));
                        File.CreateSymbolicLink(FormerBinary(h, Linked), Build(Path.Combine(dev, "updaemon")));
                        h.LinkUpdaemonCommand(Path.GetRelativePath(h.Scope.BinDirectory, FormerBinary(h, Linked)));
                        break;
                    case "through a version directory that is a link elsewhere":
                        Directory.Delete(linkedDirectory, recursive: true);
                        Build(Path.Combine(dev, "updaemon"));
                        Directory.CreateSymbolicLink(linkedDirectory, dev);
                        h.LinkUpdaemonCommand(FormerBinary(h, Linked));
                        break;
                    default:
                        throw new ArgumentException($"No such shape: {shape}", nameof(shape));
                }

                IReadOnlyList<string> before = h.Snapshot();

                Assert.Equal(dryRun, await h.VersionsMove().RunAsync(dryRun));

                h.AssertUnchangedSince(before);
                Assert.True(h.VersionsMove().IsPending());
                string kept = $"{Former(h)} stays: {h.Scope.UpdaemonCommandPath} leads into it, but not to a version kept there.";
                string[] preview = { $"Moving updaemon's own versions would do nothing: {kept}" };
                string[] warning = { $"Warning: {kept} Link the command to another updaemon, or install updaemon again, and the next run removes it." };
                Assert.Equal(dryRun ? preview : [], h.Output.Messages);
                Assert.Equal(dryRun ? [] : warning, h.Output.Errors);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RunAsync_NoFormerDirectory_ChangesNothing(bool dryRun)
        {
            using (AppHarness h = new AppHarness())
            {
                h.RunTheScopesOwnUpdaemon();
                IReadOnlyList<string> before = h.Snapshot();

                Assert.False(h.VersionsMove().IsPending());
                Assert.True(await h.VersionsMove().RunAsync(dryRun));

                h.AssertUnchangedSince(before);
                Assert.Equal(new[] { NothingToMove(h) }, h.Output.Messages);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task RunAsync_DryRun_SaysWhatItWouldDoAndChangesNothing(bool commandLeadsIntoIt)
        {
            using (AppHarness h = FormerInstall())
            {
                if (!commandLeadsIntoIt)
                {
                    File.Delete(h.Scope.UpdaemonCommandPath);
                }

                IReadOnlyList<string> before = h.Snapshot();

                Assert.True(await h.VersionsMove().RunAsync(dryRun: true));

                h.AssertUnchangedSince(before);
                string[] copy = { $"  copy updaemon 1.3.0, which {h.Scope.UpdaemonCommandPath} leads to, into {h.Scope.UpdaemonVersionsDirectory}, run it there and link the command to the copy" };
                Assert.Equal(
                    ["Moving updaemon's own versions would:", .. commandLeadsIntoIt ? copy : [], $"  remove {Former(h)}"],
                    h.Output.Messages);
            }
        }

        public static TheoryData<string> Steps => new TheoryData<string> { "copying", "running", "linking", "removing" };

        /// <summary>Makes the move's step fail, as a full disk, a refused write or a build that does not run would, until disposed.</summary>
        private static IDisposable FailAt(AppHarness h, string step)
        {
            string linked = FormerBinary(h, Linked);
            switch (step)
            {
                case "copying":
                    File.SetUnixFileMode(linked, UnixFileMode.None);
                    return new OnDispose(() => File.SetUnixFileMode(linked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
                case "running":
                    File.WriteAllText(linked, "#!/bin/sh\nexit 1\n");
                    return new OnDispose(() => File.WriteAllText(linked, Script(Linked)));
                case "linking":
                    return Unwritable.Make(h.Scope.BinDirectory);
                case "removing":
                    return Unwritable.Make(Former(h));
                default:
                    throw new ArgumentException($"No such step: {step}", nameof(step));
            }
        }

        [SkippableTheory]
        [MemberData(nameof(Steps))]
        public async Task RunAsync_AStepFails_WarnsLeavingALayoutThatRunsAndTheNextRunFinishes(string step)
        {
            Unwritable.SkipUnderRoot();
            using (AppHarness h = FormerInstall())
            {
                using (FailAt(h, step))
                {
                    Assert.False(await h.VersionsMove().RunAsync(dryRun: false));
                }

                // The command is linked to the copy only once it is complete and ran, and the former directory goes only after.
                Assert.Equal(step == "removing" ? NewBinary(h, Linked) : FormerBinary(h, Linked), h.UpdaemonLinkTarget());
                Assert.Equal(Script(Linked), File.ReadAllText(h.Scope.UpdaemonCommandPath));
                Assert.Equal(step == "removing", Directory.Exists(Path.GetDirectoryName(NewBinary(h, Linked))));
                Assert.True(h.VersionsMove().IsPending());
                string warning = Assert.Single(h.Output.Errors);
                Assert.StartsWith($"Warning: could not move updaemon's own versions to {h.Scope.UpdaemonVersionsDirectory}: ", warning);
                Assert.EndsWith(". The next run tries again.", warning);
                Assert.Empty(h.Output.Messages);

                Assert.True(await h.VersionsMove().RunAsync(dryRun: false));

                Assert.Equal(NewBinary(h, Linked), h.UpdaemonLinkTarget());
                Assert.Equal(Script(Linked), File.ReadAllText(NewBinary(h, Linked)));
                Assert.False(Directory.Exists(Former(h)));
            }
        }

        [Fact]
        public async Task UpdateThroughTheGate_MovesBeforeItUpdates()
        {
            // The timer's 'update', from the release an older updaemon updated itself to.
            using (AppHarness h = FormerInstall())
            {
                MockCommandFactory factory = new MockCommandFactory();
                factory.RegisterCommand("update", h.Update());
                LayoutUpgrades upgrades = new LayoutUpgrades(h.Converter(), h.VersionsMove());

                int exitCode = await new CommandExecutor(factory, h.Output, new MockRunLock(), AppHarness.RunningVersion, upgrades, h.Scope).ExecuteAsync(new[] { "update" });

                Assert.Equal(0, exitCode);
                Assert.Equal(new[] { h.Scope.Announcement, Moved(h) }, h.Output.Messages.Take(2));
                Assert.Equal(NewBinary(h, Linked), h.UpdaemonLinkTarget());
                Assert.False(Directory.Exists(Former(h)));
            }
        }

        [Fact]
        public async Task RunAsync_ThenSelfUpdateFromTheFormerBinary_SkipsSelfUpdateOnce()
        {
            // The timer's run on a host without SELinux: the move, then 'update' from the binary it just removed.
            using (AppHarness h = FormerInstall())
            {
                h.Executable = new RunningExecutable(FormerBinary(h, Linked));
                h.Releases.Publish(Latest);

                await h.VersionsMove().RunAsync(dryRun: false);
                Assert.True(await h.SelfUpdateAsync());

                Assert.Empty(h.Releases.Downloads);
                Assert.Equal(
                    new[] { Moved(h), $"Self-update skipped: it replaces {h.Scope.UpdaemonCommandPath}, and this updaemon is {FormerBinary(h, Linked)}." },
                    h.Output.Messages);

                // The timer's next run, from the moved binary, updates as usual.
                h.Executable = new RunningExecutable(NewBinary(h, Linked));
                Assert.True(await h.SelfUpdateAsync());

                Assert.Equal(new[] { Latest }, h.Releases.Downloads);
                Assert.Equal(NewBinary(h, Latest), h.UpdaemonLinkTarget());
            }
        }
    }
}
