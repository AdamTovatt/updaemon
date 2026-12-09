using System.Net;
using Updaemon.Common.Models;
using Updaemon.Common.Utilities;
using Updaemon.GithubDistributionService.Services;

namespace Updaemon.GithubDistributionService.Tests
{
    /// <summary>How the GitHub API's answers reach the plugin, without the network.</summary>
    public class GithubApiClientTests
    {
        private const string Api = "https://api.github.com/repos/owner/repo";

        private const string Tags = $"{Api}/git/matching-refs/tags/cli-v";

        /// <summary>
        /// Answers each address with its status in <see cref="Statuses"/>, and 404 for any other, and with its
        /// body in <see cref="Bodies"/> (one release otherwise).
        /// </summary>
        private sealed class FakeGitHub : HttpMessageHandler
        {
            public Dictionary<string, HttpStatusCode> Statuses { get; } = new Dictionary<string, HttpStatusCode>();

            public Dictionary<string, string> Bodies { get; } = new Dictionary<string, string>();

            public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                string address = request.RequestUri!.ToString();
                HttpStatusCode status = Statuses.GetValueOrDefault(address, HttpStatusCode.NotFound);
                string body = Bodies.GetValueOrDefault(address, "{\"tag_name\":\"v1.0.0\",\"assets\":[]}");
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
            }
        }

        [Fact]
        public async Task GetLatestReleaseAsync_RepositoryWithoutReleases_IsNull()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [Api] = HttpStatusCode.OK } };

            Assert.Null(await new GithubApiClient(new HttpClient(github)).GetLatestReleaseAsync("owner", "repo", token: null));
        }

        [Fact]
        public async Task GetLatestReleaseAsync_RepositoryNotFoundWithoutAToken_NeedsOne()
        {
            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(new FakeGitHub())).GetLatestReleaseAsync("owner", "repo", token: null));

            Assert.Equal(CredentialProblem.Missing, ex.Need.Problem);
        }

        [Fact]
        public async Task GetLatestReleaseAsync_RepositoryNotFoundWithAToken_SaysTheTokenMayNotReachIt()
        {
            FakeGitHub github = new FakeGitHub();

            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new GithubApiClient(new HttpClient(github)).GetLatestReleaseAsync("owner", "repo", token: "tok"));

            Assert.Equal("owner/repo was not found on GitHub: it does not exist, or the githubToken cannot read it.", ex.Message);
            Assert.All(github.Requests, request => Assert.Equal("Bearer tok", request.Headers.Authorization?.ToString()));
        }

        [Fact]
        public async Task GetLatestReleaseAsync_TokenRejected_NeedsANewOne()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [$"{Api}/releases/latest"] = HttpStatusCode.Unauthorized } };

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).GetLatestReleaseAsync("owner", "repo", token: "old"));

            Assert.Equal(CredentialProblem.Rejected, ex.Need.Problem);
        }

        [Fact]
        public async Task GetLatestReleaseAsync_WithoutAToken_SendsNoAuthorization()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [$"{Api}/releases/latest"] = HttpStatusCode.OK } };

            await new GithubApiClient(new HttpClient(github)).GetLatestReleaseAsync("owner", "repo", token: "  ");

            Assert.Null(Assert.Single(github.Requests).Headers.Authorization);
        }

        [Fact]
        public async Task DownloadReleaseAssetAsync_AsksForTheAssetsBytesWithTheToken()
        {
            using TempDirectory temp = new TempDirectory();
            FakeGitHub github = new FakeGitHub { Statuses = { [$"{Api}/releases/assets/7"] = HttpStatusCode.OK } };

            await new GithubApiClient(new HttpClient(github)).DownloadReleaseAssetAsync("owner", "repo", 7, Path.Combine(temp.Path, "asset"), token: "tok");

            HttpRequestMessage request = Assert.Single(github.Requests);
            Assert.Equal("Bearer tok", request.Headers.Authorization?.ToString());
            Assert.Equal("application/octet-stream", request.Headers.Accept.ToString());
        }

        [Fact]
        public async Task DownloadReleaseAssetAsync_TokenRejected_NeedsANewOne()
        {
            using TempDirectory temp = new TempDirectory();
            FakeGitHub github = new FakeGitHub { Statuses = { [$"{Api}/releases/assets/7"] = HttpStatusCode.Unauthorized } };

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).DownloadReleaseAssetAsync("owner", "repo", 7, Path.Combine(temp.Path, "asset"), token: "old"));

            Assert.Equal(CredentialProblem.Rejected, ex.Need.Problem);
        }

        /// <summary>A directory removed with the test.</summary>
        private sealed class TempDirectory : IDisposable
        {
            public string Path { get; } = Directory.CreateTempSubdirectory("updaemon-github-test").FullName;

            public void Dispose() => Directory.Delete(Path, recursive: true);
        }

        [Fact]
        public async Task GetMatchingTagsAsync_ReadsTheTagNamesInOneRequestWithTheToken()
        {
            FakeGitHub github = new FakeGitHub
            {
                Statuses = { [Tags] = HttpStatusCode.OK },
                Bodies = { [Tags] = "[{\"ref\":\"refs/tags/cli-v1.0.0\",\"object\":{\"sha\":\"a\"}},{\"ref\":\"refs/tags/cli-v1.1.0\"}]" },
            };

            IReadOnlyList<string> tags = await new GithubApiClient(new HttpClient(github)).GetMatchingTagsAsync("owner", "repo", "cli-v", token: "tok");

            Assert.Equal(new[] { "cli-v1.0.0", "cli-v1.1.0" }, tags);
            Assert.Equal("Bearer tok", Assert.Single(github.Requests).Headers.Authorization?.ToString());
        }

        [Fact]
        public async Task GetMatchingTagsAsync_EscapesThePrefix()
        {
            string address = $"{Api}/git/matching-refs/tags/cli%2B";
            FakeGitHub github = new FakeGitHub { Statuses = { [address] = HttpStatusCode.OK }, Bodies = { [address] = "[{\"ref\":\"refs/tags/cli+1.0.0\"}]" } };

            Assert.Equal(new[] { "cli+1.0.0" }, await new GithubApiClient(new HttpClient(github)).GetMatchingTagsAsync("owner", "repo", "cli+", token: null));
        }

        [Fact]
        public async Task GetMatchingTagsAsync_RepositoryWithoutACommit_IsEmpty()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [Tags] = HttpStatusCode.Conflict } };

            Assert.Empty(await new GithubApiClient(new HttpClient(github)).GetMatchingTagsAsync("owner", "repo", "cli-v", token: null));
        }

        [Fact]
        public async Task GetMatchingTagsAsync_NoTagMatches_IsEmpty()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [Tags] = HttpStatusCode.OK }, Bodies = { [Tags] = "[]" } };

            Assert.Empty(await new GithubApiClient(new HttpClient(github)).GetMatchingTagsAsync("owner", "repo", "cli-v", token: null));
        }

        [Fact]
        public async Task GetMatchingTagsAsync_RepositoryNotFoundWithoutAToken_NeedsOne()
        {
            FakeGitHub github = new FakeGitHub();

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).GetMatchingTagsAsync("owner", "repo", "cli-v", token: null));

            Assert.Equal(CredentialProblem.Missing, ex.Need.Problem);
            Assert.Single(github.Requests);
        }

        [Fact]
        public async Task GetMatchingTagsAsync_RepositoryNotFoundWithAToken_SaysTheTokenMayNotReachIt()
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new GithubApiClient(new HttpClient(new FakeGitHub())).GetMatchingTagsAsync("owner", "repo", "cli-v", token: "tok"));

            Assert.Equal("owner/repo was not found on GitHub: it does not exist, or the githubToken cannot read it.", ex.Message);
        }

        [Fact]
        public async Task GetMatchingTagsAsync_TokenRejected_NeedsANewOne()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [Tags] = HttpStatusCode.Unauthorized } };

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).GetMatchingTagsAsync("owner", "repo", "cli-v", token: "old"));

            Assert.Equal(CredentialProblem.Rejected, ex.Need.Problem);
        }

        [Fact]
        public async Task GetReleaseByTagAsync_ReadsTheReleaseOfTheEscapedTag()
        {
            string address = $"{Api}/releases/tags/cli%2Bv1.0.0";
            FakeGitHub github = new FakeGitHub
            {
                Statuses = { [address] = HttpStatusCode.OK },
                Bodies = { [address] = "{\"tag_name\":\"cli+v1.0.0\",\"prerelease\":true,\"assets\":[{\"id\":7,\"name\":\"cli.zip\"}]}" },
            };

            Models.GithubRelease release = (await new GithubApiClient(new HttpClient(github)).GetReleaseByTagAsync("owner", "repo", "cli+v1.0.0", token: null))!;

            Assert.Equal(("cli+v1.0.0", true), (release.TagName, release.Prerelease));
            Assert.Equal(7, Assert.Single(release.Assets).Id);
        }

        [Fact]
        public async Task GetReleaseByTagAsync_TagWithoutARelease_IsNullInOneRequest()
        {
            FakeGitHub github = new FakeGitHub();

            Assert.Null(await new GithubApiClient(new HttpClient(github)).GetReleaseByTagAsync("owner", "repo", "cli-v1.0.0", token: null));
            Assert.Single(github.Requests);
        }

        [Fact]
        public async Task GetReleaseByTagAsync_TokenRejected_NeedsANewOne()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [$"{Api}/releases/tags/cli-v1.0.0"] = HttpStatusCode.Unauthorized } };

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).GetReleaseByTagAsync("owner", "repo", "cli-v1.0.0", token: "old"));

            Assert.Equal(CredentialProblem.Rejected, ex.Need.Problem);
        }

        [Fact]
        public async Task GetLatestReleaseAsync_Found_IsTheRelease()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [$"{Api}/releases/latest"] = HttpStatusCode.OK } };

            Assert.Equal("v1.0.0", (await new GithubApiClient(new HttpClient(github)).GetLatestReleaseAsync("owner", "repo", token: null))!.TagName);
        }
    }
}
