using Updaemon.Interfaces;

namespace Updaemon.Conversion
{
    /// <summary>
    /// The upgrades of a scope's layout on disk, in the order they run: from updaemon 0.x's, then from where
    /// updaemon 1.3.0 and earlier kept their own versions. The pending ones run before any command that needs
    /// the current layout; <c>migrate</c> runs them all.
    /// </summary>
    public class LayoutUpgrades
    {
        private readonly IReadOnlyList<ILayoutUpgrade> _inOrder;

        public LayoutUpgrades(ZeroXConverter zeroXConverter, UpdaemonVersionsMove updaemonVersionsMove)
            : this(new ILayoutUpgrade[] { zeroXConverter, updaemonVersionsMove })
        {
        }

        /// <summary>For tests, which give their own upgrades.</summary>
        internal LayoutUpgrades(params ILayoutUpgrade[] inOrder)
        {
            _inOrder = inOrder;
        }

        public bool AnyPending() => _inOrder.Any(upgrade => upgrade.IsPending());

        /// <summary>Runs each pending upgrade, in order. One that leaves something out does not stop the others.</summary>
        public async Task RunPendingAsync(CancellationToken cancellationToken = default)
        {
            foreach (ILayoutUpgrade upgrade in _inOrder)
            {
                if (upgrade.IsPending())
                {
                    await upgrade.RunAsync(dryRun: false, cancellationToken);
                }
            }
        }

        /// <summary>
        /// Runs every upgrade, in order, or with <paramref name="dryRun"/> previews each; each says when it has
        /// nothing left to do. Returns whether everything was upgraded.
        /// </summary>
        public async Task<bool> RunAllAsync(bool dryRun, CancellationToken cancellationToken = default)
        {
            bool allUpgraded = true;
            foreach (ILayoutUpgrade upgrade in _inOrder)
            {
                allUpgraded &= await upgrade.RunAsync(dryRun, cancellationToken);
            }

            return allUpgraded;
        }
    }
}
