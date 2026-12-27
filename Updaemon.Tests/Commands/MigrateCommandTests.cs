using Updaemon.Commands;
using Updaemon.Conversion;
using Updaemon.Tests.Helpers;
using Updaemon.Tests.Mocks;

namespace Updaemon.Tests.Commands
{
    public class MigrateCommandTests
    {
        [Theory]
        [InlineData(new string[0], false)]
        [InlineData(new[] { "--dry-run" }, true)]
        public async Task Migrate_RunsEveryUpgradeInOrder(string[] args, bool dryRun)
        {
            List<string> ran = new List<string>();
            MockLayoutUpgrade first = new MockLayoutUpgrade { Pending = true, OnRun = () => ran.Add("first") };
            // One with nothing to do runs too: it says so, and the 0.x conversion converts what an earlier one left out.
            MockLayoutUpgrade notPending = new MockLayoutUpgrade { Pending = false, OnRun = () => ran.Add("not pending") };

            int exitCode = await new MigrateCommand(new LayoutUpgrades(first, notPending), new MockOutputWriter()).ExecuteAsync(args);

            Assert.Equal(0, exitCode);
            Assert.Equal(new[] { "first", "not pending" }, ran);
            Assert.Equal(new[] { dryRun }, first.Runs);
            Assert.Equal(new[] { dryRun }, notPending.Runs);
        }

        [Theory]
        [InlineData(new string[0], new string[0])]
        [InlineData(new[] { "--dry-run" }, new[] { "Nothing was changed." })]
        public async Task Migrate_DryRun_EndsSayingNothingWasChangedOnce(string[] args, string[] expected)
        {
            MockOutputWriter output = new MockOutputWriter();

            await new MigrateCommand(new LayoutUpgrades(new MockLayoutUpgrade(), new MockLayoutUpgrade()), output).ExecuteAsync(args);

            Assert.Equal(expected, output.Messages);
        }

        [Fact]
        public async Task Migrate_NotEverythingUpgraded_RunsTheRestAndExitsWithOne()
        {
            MockLayoutUpgrade partial = new MockLayoutUpgrade { Pending = true, Result = false };
            MockLayoutUpgrade next = new MockLayoutUpgrade { Pending = true };

            int exitCode = await new MigrateCommand(new LayoutUpgrades(partial, next), new MockOutputWriter()).ExecuteAsync(Array.Empty<string>());

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { false }, next.Runs);
        }

        [Fact]
        public async Task Migrate_DryRunWithBothUpgradesPending_PreviewsEachInOrderAndChangesNothing()
        {
            using (AppHarness h = new AppHarness(isSystem: true))
            {
                ZeroXLayout.Write(h);
                // As updaemon 1.3.0 left its own versions, beside the 0.x setup it has not converted yet.
                string linked = Path.Combine(h.Scope.FormerUpdaemonVersionsDirectory, "1.3.0", "updaemon");
                Directory.CreateDirectory(Path.GetDirectoryName(linked)!);
                File.WriteAllText(linked, "1.3.0");
                File.CreateSymbolicLink(h.Scope.UpdaemonCommandPath, linked);
                IReadOnlyList<string> before = h.Snapshot();

                Assert.Equal(0, await h.Migrate().ExecuteAsync(new[] { "--dry-run" }));

                h.AssertUnchangedSince(before);
                Assert.Empty(h.ServiceManager.MethodCalls);
                Assert.Empty(h.PluginDownloader.MethodCalls);
                Assert.Equal(
                    new[] { "Converting the updaemon 0.x setup would:", "Moving updaemon's own versions would:", "Nothing was changed." },
                    h.Output.Messages.Where(message => !message.StartsWith(' ')));
            }
        }

        [Theory]
        [InlineData(false, "An updaemon 0.x setup is system-wide; convert one with 'sudo updaemon migrate'.")]
        [InlineData(true, "There is no updaemon 0.x setup to convert.")]
        public async Task Migrate_NothingToUpgrade_SaysSoForEachAndChangesNothing(bool isSystem, string zeroX)
        {
            using (AppHarness h = new AppHarness(isSystem))
            {
                h.RunTheScopesOwnUpdaemon();
                IReadOnlyList<string> before = h.Snapshot();

                Assert.Equal(0, await h.Migrate().ExecuteAsync(Array.Empty<string>()));

                h.AssertUnchangedSince(before);
                Assert.Equal(new[] { zeroX, $"updaemon's own versions are in {h.Scope.UpdaemonVersionsDirectory}; there is nothing to move." }, h.Output.Messages);
            }
        }

        [Theory]
        [InlineData(new[] { "--force" }, "Error: Unknown option '--force'.")]
        [InlineData(new[] { "my-api" }, "Usage: updaemon migrate [--dry-run]")]
        public async Task Migrate_OtherArguments_AreRefusedWithoutUpgrading(string[] args, string expected)
        {
            MockLayoutUpgrade upgrade = new MockLayoutUpgrade { Pending = true };
            MockOutputWriter output = new MockOutputWriter();

            int exitCode = await new MigrateCommand(new LayoutUpgrades(upgrade), output).ExecuteAsync(args);

            Assert.Equal(1, exitCode);
            Assert.Equal(new[] { expected }, output.Errors);
            Assert.Empty(upgrade.Runs);
        }
    }
}
