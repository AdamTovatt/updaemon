using System.Net;
using System.Text;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// GitHub without the network, serving one <see cref="FakeUpdaemonRelease"/>. It follows redirects as HttpClient's own
    /// handler does, so the response's request is the one it ended at; at any address the release lacks there is nothing (404).
    /// </summary>
    public sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly FakeUpdaemonRelease _release;

        public FakeGitHub(FakeUpdaemonRelease release)
        {
            _release = release;
        }

        /// <summary>Every address asked for, in order.</summary>
        public List<string> Requested { get; } = new List<string>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            Requested.Add(url);
            string answered = url;
            while (_release.Redirects.TryGetValue(answered, out string? target))
            {
                answered = target;
            }

            HttpRequestMessage endedAt = answered == url ? request : new HttpRequestMessage(request.Method, answered);
            // A stream, as a real response body is, not a buffer: HttpContent handles the two differently.
            return Task.FromResult(_release.Content.TryGetValue(answered, out string? content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(content))), RequestMessage = endedAt }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = endedAt });
        }
    }
}
