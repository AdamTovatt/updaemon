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

        private const string Releases = $"{Api}/releases?per_page=100";

        /// <summary>
        /// Answers each address with its status in <see cref="Statuses"/>, and 404 for any other; with its body
        /// in <see cref="Bodies"/> (one release otherwise) and its <c>Link</c> header in <see cref="Links"/>.
        /// </summary>
        private sealed class FakeGitHub : HttpMessageHandler
        {
            public Dictionary<string, HttpStatusCode> Statuses { get; } = new Dictionary<string, HttpStatusCode>();

            public Dictionary<string, string> Bodies { get; } = new Dictionary<string, string>();

            public Dictionary<string, string> Links { get; } = new Dictionary<string, string>();

            public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                string address = request.RequestUri!.ToString();
                HttpStatusCode status = Statuses.GetValueOrDefault(address, HttpStatusCode.NotFound);
                string body = Bodies.GetValueOrDefault(address, "{\"tag_name\":\"v1.0.0\",\"assets\":[]}");
                HttpResponseMessage response = new HttpResponseMessage(status) { Content = new StringContent(body) };
                if (Links.TryGetValue(address, out string? link))
                {
                    response.Headers.TryAddWithoutValidation("Link", link);
                }

                return Task.FromResult(response);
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
        public async Task GetReleasesAsync_SeveralPages_FollowsTheLinkToEachWithTheToken()
        {
            string second = $"{Api}/releases?per_page=100&page=2";
            FakeGitHub github = new FakeGitHub
            {
                Statuses = { [Releases] = HttpStatusCode.OK, [second] = HttpStatusCode.OK },
                Bodies =
                {
                    [Releases] = "[{\"tag_name\":\"cli-v2.0.0\",\"draft\":true,\"assets\":[]},{\"tag_name\":\"server-v9.0.0\",\"prerelease\":true,\"assets\":[]}]",
                    [second] = "[{\"tag_name\":\"cli-v1.0.0\",\"assets\":[{\"id\":7,\"name\":\"cli.zip\"}]}]",
                },
                Links =
                {
                    [Releases] = $"<{second}>; rel=\"next\", <{second}>; rel=\"last\"",
                    [second] = $"<{Releases}&page=1>; rel=\"prev\", <{Releases}&page=1>; rel=\"first\"",
                },
            };

            IReadOnlyList<Models.GithubRelease> releases = await new GithubApiClient(new HttpClient(github)).GetReleasesAsync("owner", "repo", token: "tok");

            Assert.Equal(new[] { "cli-v2.0.0", "server-v9.0.0", "cli-v1.0.0" }, releases.Select(release => release.TagName));
            Assert.Equal(new[] { Releases, second }, github.Requests.Select(request => request.RequestUri!.ToString()));
            Assert.All(github.Requests, request => Assert.Equal("Bearer tok", request.Headers.Authorization?.ToString()));
        }

        [Fact]
        public async Task GetReleasesAsync_ReadsDraftPrereleaseAndAssets()
        {
            FakeGitHub github = new FakeGitHub
            {
                Statuses = { [Releases] = HttpStatusCode.OK },
                Bodies =
                {
                    [Releases] = "[{\"tag_name\":\"a\",\"draft\":true,\"assets\":[]},{\"tag_name\":\"b\",\"prerelease\":true,\"assets\":[]},{\"tag_name\":\"c\",\"assets\":[{\"id\":7,\"name\":\"cli.zip\"}]}]",
                },
            };

            IReadOnlyList<Models.GithubRelease> releases = await new GithubApiClient(new HttpClient(github)).GetReleasesAsync("owner", "repo", token: null);

            Assert.Equal(new[] { true, false, false }, releases.Select(release => release.Draft));
            Assert.Equal(new[] { false, true, false }, releases.Select(release => release.Prerelease));
            Models.GithubAsset asset = Assert.Single(releases[2].Assets);
            Assert.Equal((7L, "cli.zip"), (asset.Id, asset.Name));
        }

        [Fact]
        public async Task GetReleasesAsync_RepositoryWithoutReleases_IsEmpty()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [Releases] = HttpStatusCode.OK }, Bodies = { [Releases] = "[]" } };

            Assert.Empty(await new GithubApiClient(new HttpClient(github)).GetReleasesAsync("owner", "repo", token: null));
        }

        [Fact]
        public async Task GetReleasesAsync_RepositoryNotFoundWithoutAToken_NeedsOne()
        {
            FakeGitHub github = new FakeGitHub();

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).GetReleasesAsync("owner", "repo", token: null));

            Assert.Equal(CredentialProblem.Missing, ex.Need.Problem);
            Assert.Single(github.Requests);
        }

        [Fact]
        public async Task GetReleasesAsync_RepositoryNotFoundWithAToken_SaysTheTokenMayNotReachIt()
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new GithubApiClient(new HttpClient(new FakeGitHub())).GetReleasesAsync("owner", "repo", token: "tok"));

            Assert.Equal("owner/repo was not found on GitHub: it does not exist, or the githubToken cannot read it.", ex.Message);
        }

        [Fact]
        public async Task GetReleasesAsync_TokenRejected_NeedsANewOne()
        {
            FakeGitHub github = new FakeGitHub { Statuses = { [Releases] = HttpStatusCode.Unauthorized } };

            CredentialNeededException ex = await Assert.ThrowsAsync<CredentialNeededException>(
                () => new GithubApiClient(new HttpClient(github)).GetReleasesAsync("owner", "repo", token: "old"));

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
