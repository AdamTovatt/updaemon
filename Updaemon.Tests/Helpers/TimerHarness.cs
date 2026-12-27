using Updaemon.Configuration;
using Updaemon.Models;
using Updaemon.Services;

namespace Updaemon.Tests.Helpers
{
    /// <summary>A <see cref="LinuxTimerManager"/> with units in a temporary directory and a <see cref="FakeSystemctl"/>.</summary>
    internal sealed class TimerHarness : IDisposable
    {
        private readonly TempFileHelper _temp = new TempFileHelper();

        public TimerHarness(bool isSystem = false)
        {
            Scope = TestScope.Create(_temp.TempDirectory, isSystem);
            Directory.CreateDirectory(Scope.UnitDirectory);
            TimerUnitPath = Path.Combine(Scope.UnitDirectory, "updaemon.timer");
            ServiceUnitPath = Path.Combine(Scope.UnitDirectory, "updaemon.service");
            Systemctl = new FakeSystemctl(Scope, TimerUnitPath);
            Manager = new LinuxTimerManager(Scope, new Systemctl(Scope) { Process = Systemctl.RunAsync });
        }

        public UpdaemonScope Scope { get; }

        public string TimerUnitPath { get; }

        public string ServiceUnitPath { get; }

        public FakeSystemctl Systemctl { get; }

        public LinuxTimerManager Manager { get; }

        public Task SetAsync(TimeSpan interval, CancellationToken cancellationToken = default) =>
            Manager.SetTimerAsync(interval, new ReachableServiceManager(), cancellationToken);

        public Task RemoveAsync() => Manager.RemoveTimerAsync(new ReachableServiceManager());

        /// <summary>All there is to a timer, to compare before and after: both units, null where there is none, and what systemd made of it.</summary>
        public (string? TimerUnit, string? ServiceUnit, bool IsEnabled, string? Running) State() =>
            (Read(TimerUnitPath), Read(ServiceUnitPath), Systemctl.IsEnabled, Systemctl.Running);

        public void Dispose() => _temp.Dispose();

        private static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
    }
}
