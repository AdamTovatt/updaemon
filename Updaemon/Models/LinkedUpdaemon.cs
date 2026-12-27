using Updaemon.Configuration;

namespace Updaemon.Models
{
    /// <summary>The version of updaemon the scope's <c>updaemon</c> command leads to, and its binary there.</summary>
    public sealed record LinkedUpdaemon(UpdaemonVersion Version, string Binary);
}
