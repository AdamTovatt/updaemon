namespace Updaemon.Models
{
    /// <summary>
    /// A version of updaemon was not put in place: it could not be written or linked, or did not run as that
    /// version. The message says why. The <c>updaemon</c> command still leads where it did.
    /// </summary>
    public sealed class UpdaemonPlacementException : Exception
    {
        public UpdaemonPlacementException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }
}
