namespace Updaemon.Tests.Helpers
{
    /// <summary>Undoes what a test changed, such as a mode or the umask, when disposed.</summary>
    public sealed class OnDispose(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
