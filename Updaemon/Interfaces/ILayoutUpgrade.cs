namespace Updaemon.Interfaces
{
    /// <summary>
    /// One upgrade of a scope's layout on disk: from what an older updaemon left to what this one reads.
    /// </summary>
    public interface ILayoutUpgrade
    {
        /// <summary>Whether the scope still has the older layout, which no command that reads the scope may see.</summary>
        bool IsPending();

        /// <summary>
        /// Upgrades what is left to upgrade, or with <paramref name="dryRun"/> only says what it would do; when
        /// nothing is left, says so and changes nothing. Returns whether everything was upgraded; what was not is
        /// reported with the reason, and commands still run on what is left. Throws only when they cannot.
        /// </summary>
        Task<bool> RunAsync(bool dryRun, CancellationToken cancellationToken = default);
    }
}
