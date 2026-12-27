namespace Updaemon.Models
{
    /// <summary>
    /// A build of updaemon does not run here, or does not run as the version it was to be put in place as;
    /// the message says how. Nothing was linked to it.
    /// </summary>
    public sealed class UnrunnableBuildException : Exception
    {
        public UnrunnableBuildException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }
}
