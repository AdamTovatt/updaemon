using Updaemon.Configuration;
using Updaemon.Conversion;
using Updaemon.Models;
using Updaemon.Services;
using Updaemon.Tests.Helpers;

namespace Updaemon.Tests.Services
{
    /// <summary>
    /// <see cref="LinuxTimerManager"/> without systemctl, which <see cref="FakeSystemctl"/> stands in for.
    /// </summary>
    public class LinuxTimerManagerTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BuildServiceUnit_RunsTheScopesUpdaemonCommand(bool isSystem)
        {
            UpdaemonScope scope = TestScope.Create("/t", isSystem);

            string unit = LinuxTimerManager.BuildServiceUnit(scope.UpdaemonCommandPath);

            Assert.Contains($"ExecStart=\"{scope.BinDirectory}/updaemon\" update --timer --if-due\n", unit);
        }

        [Fact]
        public async Task SetTimerAsync_RunFromABinaryOutsideTheScope_RunsTheScopesUpdaemonCommand()
        {
            // The test host runs from outside the scope, as a download or a dev build does when it sets the timer.
            using (TimerHarness h = new TimerHarness())
            {
                await h.SetAsync(TimeSpan.FromHours(1));

                string unit = File.ReadAllText(h.ServiceUnitPath);
                Assert.Contains($"ExecStart=\"{h.Scope.UpdaemonCommandPath}\" ", unit);
                Assert.DoesNotContain(Environment.ProcessPath!, unit);
            }
        }

        [Theory]
        [InlineData("30s", "30s", "1500ms", "30s")]
        [InlineData("45m", "45m", "30000ms", "45m")]
        [InlineData("1h", "1h", "30000ms", "1h")]
        [InlineData("90m", "45m", "15000ms", "90m")]
        [InlineData("7h", "1h", "4286ms", "7h")]
        [InlineData("24h", "1h", "1250ms", "1d")]
        [InlineData("3601s", "1801s", "15000ms", "3601s")]
        // Never 0, however many steps share the tolerance.
        [InlineData("10000d", "1h", "1ms", "10000d")]
        public void BuildTimerUnit_ChecksInStepsOfAtMostAnHourAndRecordsTheInterval(string interval, string step, string accuracy, string recorded)
        {
            string unit = LinuxTimerManager.BuildTimerUnit(TimerInterval.Parse(interval)!.Value);

            Assert.Equal(
                new[] { $"AccuracySec={accuracy}", "OnActiveSec=5m", $"OnUnitActiveSec={step}", $"X-UpdaemonInterval={recorded}" },
                TimerSection(unit).Order(StringComparer.Ordinal));
        }

        /// <summary>The lines of the unit's [Timer] section, a repeated one as often as it is there.</summary>
        private static IReadOnlyList<string> TimerSection(string unit) => unit.Split('\n')
            .SkipWhile(line => line != "[Timer]").Skip(1).TakeWhile(line => !line.StartsWith('['))
            .Where(line => line.Length > 0).ToArray();

        [Theory]
        [InlineData("30s")]
        [InlineData("45m")]
        [InlineData("90m")]
        [InlineData("7h")]
        [InlineData("24h")]
        [InlineData("1d")]
        public void ReadInterval_ReadsBackWhatBuildTimerUnitWrote(string interval)
        {
            TimeSpan parsed = TimerInterval.Parse(interval)!.Value;

            Assert.Equal(parsed, LinuxTimerManager.ReadInterval(LinuxTimerManager.BuildTimerUnit(parsed)));
        }

        /// <summary>
        /// The next update after one, with a boot in between whose check finds nothing due, or without a boot,
        /// played through the unit's own steps. Late by at most one step, or by what rounding the steps up adds.
        /// </summary>
        [Theory]
        [InlineData("1d", null, 0)]
        [InlineData("1d", 30, 3600)]
        [InlineData("1d", 1380, 3600)]
        [InlineData("1d", 1433, 3600)]
        [InlineData("7h", 410, 3600)]
        [InlineData("90m", null, 0)]
        [InlineData("90m", 80, 2700)]
        [InlineData("45m", 35, 2700)]
        [InlineData("3601s", null, 1)]
        [InlineData("3601s", 50, 1801)]
        public void BuildTimerUnit_ABootCheckThatFindsNothingDue_PutsTheUpdateOffByAtMostAStep(string interval, int? bootMinutesAfterTheUpdate, int mostSecondsLate)
        {
            TimeSpan every = TimerInterval.Parse(interval)!.Value;
            string unit = LinuxTimerManager.BuildTimerUnit(every);
            TimeSpan step = TimerInterval.Parse(TimerSection(unit).Single(line => line.StartsWith("OnUnitActiveSec=", StringComparison.Ordinal)).Split('=')[1])!.Value;
            DateTimeOffset updated = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            UpdateRun last = new UpdateRun(updated, updated, UpdateStarter.Timer, Array.Empty<UpdateFailure>());

            DateTimeOffset check = updated + (bootMinutesAfterTheUpdate is int minutes ? TimeSpan.FromMinutes(minutes + 5) : step);
            if (bootMinutesAfterTheUpdate != null)
            {
                Assert.False(last.IsNextDue(every, check));
            }

            DateTimeOffset latest = updated + every + TimeSpan.FromSeconds(mostSecondsLate);
            while (!last.IsNextDue(every, check) && check <= latest)
            {
                check += step;
            }

            Assert.InRange(check, updated + every - TimerInterval.Tolerance(every), latest);
        }

        [SkippableTheory]
        [InlineData("30s")]
        [InlineData("45m")]
        [InlineData("90m")]
        [InlineData("7h")]
        [InlineData("24h")]
        [InlineData("1d")]
        public async Task BuildTimerUnit_IsAcceptedBySystemd(string interval)
        {
            ProcessRunner.Result result = await VerifyAsync(LinuxTimerManager.BuildTimerUnit(TimerInterval.Parse(interval)!.Value));

            Assert.True(result.Success, result.StdErr);
            Assert.DoesNotContain("updaemon.timer", result.StdErr);
        }

        /// <summary>The check above means nothing if systemd-analyze lets through what issue #31 reported.</summary>
        [SkippableFact]
        public async Task SystemdAnalyze_RefusesAnHourOf24()
        {
            Assert.False((await VerifyAsync(ZeroXTimerUnit.Replace("0/1:", "0/24:"))).Success);
        }

        /// <summary>Checks the timer unit, with the service it starts, in a directory of its own. Skips the test where there is no systemd-analyze.</summary>
        private static async Task<ProcessRunner.Result> VerifyAsync(string timerUnit)
        {
            string[] path = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':');
            Skip.IfNot(path.Any(directory => File.Exists(Path.Combine(directory, "systemd-analyze"))), "There is no systemd-analyze here.");

            using (TempFileHelper temp = new TempFileHelper())
            {
                string timerPath = Path.Combine(temp.TempDirectory, "updaemon.timer");
                await File.WriteAllTextAsync(timerPath, timerUnit);
                await File.WriteAllTextAsync(Path.Combine(temp.TempDirectory, "updaemon.service"), LinuxTimerManager.BuildServiceUnit("/bin/true"));
                return await ProcessRunner.RunAsync("systemd-analyze", ["verify", timerPath], CancellationToken.None);
            }
        }

        [Fact]
        public async Task FindZeroXTimerAsync_NoTimerUnit_FindsNone()
        {
            Assert.Null(await new LinuxTimerManager(TestScope.Create("/t", isSystem: true)).FindZeroXTimerAsync());
        }

        private const string ZeroXTimerUnit = "[Unit]\nDescription=Run updaemon update periodically\n\n[Timer]\nOnCalendar=0/1:00:00\nPersistent=true\n\n[Install]\nWantedBy=timers.target\n";

        private const string ZeroXServiceUnit = "[Unit]\nDescription=Updaemon update service\n\n[Service]\nType=oneshot\nExecStart=\"/t/bin/updaemon\" update\n";

        [Fact]
        public void ZeroXTimerFrom_ZeroXUnitsThatAreOn_AreRewrittenKeepingTheirInterval()
        {
            UpdaemonScope scope = TestScope.Create("/t", isSystem: true);

            ZeroXTimer? timer = new LinuxTimerManager(scope).ZeroXTimerFrom(enabled: true, ZeroXTimerUnit, ZeroXServiceUnit);

            Assert.Equal(BothUnits(scope), timer!.Files);
            Assert.True(timer.IsOn);
            Assert.Equal(TimeSpan.FromHours(1), timer.Interval);
        }

        private static string[] BothUnits(UpdaemonScope scope) =>
            [Path.Combine(scope.UnitDirectory, "updaemon.timer"), Path.Combine(scope.UnitDirectory, "updaemon.service")];

        [Fact]
        public void ZeroXTimerFrom_TurnedOff_IsFoundOffToBeRemoved()
        {
            UpdaemonScope scope = TestScope.Create("/t", isSystem: true);

            ZeroXTimer? timer = new LinuxTimerManager(scope).ZeroXTimerFrom(enabled: false, ZeroXTimerUnit, ZeroXServiceUnit);

            Assert.Equal(BothUnits(scope), timer!.Files);
            Assert.False(timer.IsOn);
            Assert.Null(timer.Interval);
        }

        [Theory]
        [InlineData(" --timer")]
        [InlineData(" --timer --if-due")]
        public void ZeroXTimerFrom_ThisUpdaemonsOwn_IsLeftAlone(string options)
        {
            UpdaemonScope scope = TestScope.Create("/t", isSystem: true);

            Assert.Null(new LinuxTimerManager(scope).ZeroXTimerFrom(enabled: true, ZeroXTimerUnit, ZeroXServiceUnit.Replace(" update\n", $" update{options}\n")));
        }

        [Fact]
        public void ZeroXTimerFrom_OnWithAnIntervalItCannotRead_IsLeftAlone()
        {
            UpdaemonScope scope = TestScope.Create("/t", isSystem: true);

            Assert.Null(new LinuxTimerManager(scope).ZeroXTimerFrom(enabled: true, ZeroXTimerUnit.Replace("0/1:00:00", "daily"), ZeroXServiceUnit));
        }

        [Fact]
        public async Task RemoveZeroXTimerAsync_TimerThatIsOn_KeepsTheUnitsSetTimerRewrote()
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                UpdaemonScope scope = TestScope.Create(temp.TempDirectory, isSystem: true);
                Directory.CreateDirectory(scope.UnitDirectory);
                foreach (string unit in BothUnits(scope))
                {
                    await File.WriteAllTextAsync(unit, "rewritten");
                }

                await new LinuxTimerManager(scope).RemoveZeroXTimerAsync(new ZeroXTimer(BothUnits(scope), IsOn: true, TimeSpan.FromHours(1)), new ReachableServiceManager());

                Assert.All(BothUnits(scope), unit => Assert.Equal("rewritten", File.ReadAllText(unit)));
            }
        }

        [Theory]
        [InlineData("*:*:0/30", 30)]
        [InlineData("*:0/5:00", 300)]
        [InlineData("0/2:00:00", 7200)]
        [InlineData("0/24:00:00", 86400)]
        public void ReadInterval_ReadsTheCalendarLineOfEarlierVersions(string calendar, int expectedSeconds)
        {
            Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), LinuxTimerManager.ReadInterval(ZeroXTimerUnit.Replace("0/1:00:00", calendar)));
        }

        [Fact]
        public void ReadInterval_EditedByHandIntoWhatUpdaemonDoesNotWrite_IsUnknown()
        {
            string unit = LinuxTimerManager.BuildTimerUnit(TimeSpan.FromHours(1));

            Assert.Null(LinuxTimerManager.ReadInterval(unit.Replace("X-UpdaemonInterval=1h", "X-UpdaemonInterval=1h 30min")));
        }

        [Fact]
        public async Task SetTimerAsync_ReplacingATimer_RunsTheNewOne()
        {
            using (TimerHarness h = new TimerHarness())
            {
                await h.SetAsync(TimeSpan.FromHours(1));
                await h.SetAsync(TimeSpan.FromDays(1));

                Assert.True(h.Systemctl.IsEnabled);
                Assert.Equal(LinuxTimerManager.BuildTimerUnit(TimeSpan.FromDays(1)), h.Systemctl.Running);
            }
        }

        [Fact]
        public async Task SetTimerAsync_NewTimerDoesNotStart_RunsThePreviousOneAsItWas()
        {
            using (TimerHarness h = new TimerHarness(isSystem: true))
            {
                h.Systemctl.Refused = "X-UpdaemonInterval=1d";
                await h.SetAsync(TimeSpan.FromHours(1));
                // A service unit an earlier version wrote comes back too.
                await File.WriteAllTextAsync(h.ServiceUnitPath, ZeroXServiceUnit);

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.SetAsync(TimeSpan.FromDays(1)));

                Assert.Equal(
                    "systemctl restart updaemon.timer failed (exit 1): Unit updaemon.timer has a bad unit file setting. The update timer is back as it was.",
                    ex.Message);
                string hourly = LinuxTimerManager.BuildTimerUnit(TimeSpan.FromHours(1));
                Assert.Equal((hourly, ZeroXServiceUnit, true, hourly), h.State());
                Assert.Equal(new TimerState.On(TimeSpan.FromHours(1)), await TimerState.ReadAsync(h.Manager, CancellationToken.None));
            }
        }

        /// <summary>A service unit without a timer is not updaemon's timer, but is not updaemon's to delete either.</summary>
        [Theory]
        [InlineData(null)]
        [InlineData(ZeroXServiceUnit)]
        public async Task SetTimerAsync_FirstTimerDoesNotStart_LeavesNone(string? serviceUnit)
        {
            using (TimerHarness h = new TimerHarness(isSystem: true))
            {
                h.Systemctl.Refused = "X-UpdaemonInterval=1d";
                if (serviceUnit != null)
                {
                    await File.WriteAllTextAsync(h.ServiceUnitPath, serviceUnit);
                }

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.SetAsync(TimeSpan.FromDays(1)));

                Assert.EndsWith("has a bad unit file setting. The update timer is off, as before.", ex.Message);
                Assert.Equal((null, serviceUnit, false, null), h.State());
                Assert.Equal(new TimerState.Off(), await TimerState.ReadAsync(h.Manager, CancellationToken.None));
            }
        }

        /// <summary>What was changed by then differs: the units only, or also what systemd loaded and enabled.</summary>
        [Theory]
        [InlineData("daemon-reload", true)]
        [InlineData("enable", true)]
        [InlineData("restart", true)]
        [InlineData("daemon-reload", false)]
        [InlineData("enable", false)]
        [InlineData("restart", false)]
        public async Task SetTimerAsync_AnyStepFails_LeavesTheTimerAsItWas(string verb, bool hadTimer)
        {
            using (TimerHarness h = new TimerHarness())
            {
                if (hadTimer)
                {
                    await h.SetAsync(TimeSpan.FromHours(1));
                }

                (string?, string?, bool, string?) before = h.State();
                h.Systemctl.FailOnce.Add(verb);

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.SetAsync(TimeSpan.FromDays(1)));

                Assert.EndsWith(hadTimer ? $"{verb} was refused. The update timer is back as it was." : $"{verb} was refused. The update timer is off, as before.", ex.Message);
                Assert.Equal(before, h.State());
            }
        }

        [Theory]
        [InlineData("is-enabled")]
        [InlineData("show")]
        public async Task SetTimerAsync_ThePreviousTimerCannotBeRead_ChangesNothing(string verb)
        {
            using (TimerHarness h = new TimerHarness())
            {
                await h.SetAsync(TimeSpan.FromHours(1));
                (string?, string?, bool, string?) before = h.State();
                List<string> verbs = new List<string>();
                h.Systemctl.OnVerb = verbs.Add;
                h.Systemctl.FailOnce.Add(verb);

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.SetAsync(TimeSpan.FromDays(1)));

                Assert.Contains($"{verb} was refused.", ex.Message);
                Assert.Equal(before, h.State());
                Assert.Empty(verbs.Except(["is-enabled", "show"]));
            }
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task SetTimerAsync_Fails_PutsBackWhetherItWasEnabledAndWhetherItRan(bool enabled, bool running)
        {
            using (TimerHarness h = new TimerHarness(isSystem: true))
            {
                h.Systemctl.Refused = "X-UpdaemonInterval=1d";
                await File.WriteAllTextAsync(h.TimerUnitPath, ZeroXTimerUnit);
                h.Systemctl.IsEnabled = enabled;
                h.Systemctl.Running = running ? ZeroXTimerUnit : null;
                (string?, string?, bool, string?) before = h.State();

                await Assert.ThrowsAsync<InvalidOperationException>(() => h.SetAsync(TimeSpan.FromDays(1)));

                Assert.Equal(before, h.State());
            }
        }

        [Fact]
        public async Task SetTimerAsync_Cancelled_PutsThePreviousTimerBackAndIsStillCancelled()
        {
            using (TimerHarness h = new TimerHarness())
            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                await h.SetAsync(TimeSpan.FromHours(1));
                (string?, string?, bool, string?) before = h.State();
                h.Systemctl.OnVerb = verb =>
                {
                    if (verb == "restart")
                    {
                        cancellation.Cancel();
                    }
                };

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.SetAsync(TimeSpan.FromDays(1), cancellation.Token));

                Assert.Equal(before, h.State());
            }
        }

        [Fact]
        public async Task SetTimerAsync_ThePreviousTimerDoesNotStartEither_SaysBoth()
        {
            using (TimerHarness h = new TimerHarness(isSystem: true))
            {
                await h.SetAsync(TimeSpan.FromHours(1));
                h.Systemctl.Refused = "[Timer]";

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => h.SetAsync(TimeSpan.FromDays(1)));

                Assert.Contains("bad unit file setting. Putting back the update timer as it was failed too: systemctl restart", ex.Message);
            }
        }

        [Fact]
        public async Task RemoveTimerAsync_StopsAndDisablesTheTimerAndDeletesItsUnits()
        {
            using (TimerHarness h = new TimerHarness())
            {
                await h.SetAsync(TimeSpan.FromHours(1));

                await h.RemoveAsync();

                Assert.Equal((null, null, false, null), h.State());
                Assert.Equal(new TimerState.Off(), await TimerState.ReadAsync(h.Manager, CancellationToken.None));
            }
        }

        [Theory]
        [InlineData("stop", "The update timer could not be stopped: stop was refused.")]
        [InlineData("disable", "The update timer could not be disabled: disable was refused.")]
        public async Task RemoveTimerAsync_TimerStaysOn_FailsAndKeepsItsUnits(string verb, string expected)
        {
            using (TimerHarness h = new TimerHarness())
            {
                await h.SetAsync(TimeSpan.FromHours(1));
                h.Systemctl.FailOnce.Add(verb);

                InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(h.RemoveAsync);

                Assert.Equal(expected, ex.Message);
                Assert.True(File.Exists(h.TimerUnitPath));
                Assert.True(File.Exists(h.ServiceUnitPath));
            }
        }

        [Fact]
        public async Task RemoveTimerAsync_NoTimer_IsQuiet()
        {
            using (TimerHarness h = new TimerHarness())
            {
                await h.RemoveAsync();
            }
        }

        [Fact]
        public async Task GetCurrentIntervalAsync_ReadsTheTimerUnit()
        {
            using (TimerHarness h = new TimerHarness())
            {
                await File.WriteAllTextAsync(h.TimerUnitPath, LinuxTimerManager.BuildTimerUnit(TimeSpan.FromMinutes(5)));

                Assert.Equal(TimeSpan.FromMinutes(5), await h.Manager.GetCurrentIntervalAsync());
            }
        }
    }
}
