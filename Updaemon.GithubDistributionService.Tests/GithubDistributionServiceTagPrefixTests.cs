using Updaemon.Common;
using Updaemon.Common.Utilities;
using Updaemon.GithubDistributionService.Interfaces;
using Updaemon.GithubDistributionService.Models;

namespace Updaemon.GithubDistributionService.Tests
{
    /// <summary>A remote with <c>@prefix</c> takes the release of the highest version whose tag carries it, not the repository's latest.</summary>
    public class GithubDistributionServiceTagPrefixTests : IDisposable
    {
        private readonly IGithubApiClient _apiClient = Substitute.For<IGithubApiClient>();

        private readonly List<string> _tags = new List<string>();

        private readonly string _targetPath = Path.Combine(Path.GetTempPath(), $"github-prefix-{Guid.NewGuid():N}");

        public GithubDistributionServiceTagPrefixTests()
        {
            // As GitHub's matching-refs does, only the tags that start with the prefix asked for.
            _apiClient.GetMatchingTagsAsync(Arg.Is("owner"), Arg.Is("repo"), Arg.Any<string>(), Arg.Is<string?>(token => token == null), Arg.Any<CancellationToken>())
                .Returns(call => (IReadOnlyList<string>)_tags.Where(tag => tag.StartsWith(call.ArgAt<string>(2), StringComparison.Ordinal)).ToList());
        }

        public void Dispose()
        {
            if (Directory.Exists(_targetPath))
            {
                Directory.Delete(_targetPath, recursive: true);
            }
        }

        private GithubDistributionService Service() =>
            new GithubDistributionService(_apiClient, new VersionParser(), Substitute.For<IDownloadPostProcessor>());

        private static GithubRelease Release(string tag, long assetId = 0, bool prerelease = false) =>
            new GithubRelease
            {
                TagName = tag,
                Prerelease = prerelease,
                Assets = new[] { new GithubAsset { Id = assetId, Name = "byteshelf-cli-linux-arm64.zip" } },
            };

        /// <summary>Tags each release and serves it by its tag.</summary>
        private void Publishes(params GithubRelease[] releases)
        {
            foreach (GithubRelease release in releases)
            {
                _tags.Add(release.TagName);
                _apiClient.GetReleaseByTagAsync("owner", "repo", release.TagName, null, Arg.Any<CancellationToken>()).Returns(release);
            }
        }

        /// <summary>Tags without a published release: GitHub serves none for them, nor a draft on them.</summary>
        private void TagsOnly(params string[] tags) => _tags.AddRange(tags);

        [Fact]
        public async Task GetLatestVersionAsync_TakesTheHighestVersionAndFetchesOnlyItsRelease()
        {
            Publishes(Release("server-v9.0.0"), Release("cli-v4.0.1"), Release("cli-v4.10.0"), Release("cli-v4.2.0"));

            Version? version = await Service().GetLatestVersionAsync("owner/repo@cli-v");

            Assert.Equal(new Version(4, 10, 0), version);
            await _apiClient.ReceivedWithAnyArgs(1).GetReleaseByTagAsync(default!, default!, default!, default);
        }

        [Fact]
        public async Task GetLatestVersionAsync_AnotherAppsTagStartingWithThePrefix_IsNotTaken()
        {
            Publishes(Release("cli-plugin-v2.0.0"), Release("cli-v1.0.0"));

            Assert.Equal(new Version(1, 0, 0), await Service().GetLatestVersionAsync("owner/repo@cli-"));
        }

        [Fact]
        public async Task GetLatestVersionAsync_PrefixWithDigits_DoesNotReadThemAsTheVersion()
        {
            Publishes(Release("s3-v1.2.0"));

            Assert.Equal(new Version(1, 2, 0), await Service().GetLatestVersionAsync("owner/repo@s3-v"));
        }

        [Fact]
        public async Task GetLatestVersionAsync_TagsWithoutAPublishedReleaseAndPrereleases_AreSteppedPast()
        {
            // cli-v5.0.0 stands for a draft, which GitHub serves by no tag.
            TagsOnly("cli-v6.0.0", "cli-v5.0.0");
            Publishes(Release("cli-v4.2.0", prerelease: true), Release("cli-v4.0.0"));

            Assert.Equal(new Version(4, 0, 0), await Service().GetLatestVersionAsync("owner/repo@cli-v"));
        }

        [Fact]
        public async Task GetLatestVersionAsync_NoReleaseCarriesThePrefix_IsNoVersion()
        {
            TagsOnly("cli-v6.0.0");
            Publishes(Release("server-v9.0.0"), Release("cli-v5.0.0", prerelease: true));

            // As for a repository without a release: update reports no released version rather than a failure.
            Assert.Null(await Service().GetLatestVersionAsync("owner/repo@cli-v"));
        }

        [Fact]
        public async Task DownloadVersionAsync_PrefixAndPattern_TakesThePatternsAssetFromTheReleaseOfThatVersion()
        {
            GithubRelease older = new GithubRelease
            {
                TagName = "cli-v4.0.1",
                Assets = new[]
                {
                    new GithubAsset { Id = 41, Name = "byteshelf-cli.zip" },
                    new GithubAsset { Id = 42, Name = "byteshelf-cli-extras.zip" },
                },
            };
            Publishes(Release("server-v4.0.1", assetId: 90), Release("cli-v4.1.0", assetId: 410), older);

            await Service().DownloadVersionAsync("owner/repo@cli-v/byteshelf-cli.zip", new Version(4, 0, 1), "linux-arm64", _targetPath);

            await _apiClient.Received(1).DownloadReleaseAssetAsync(Arg.Is("owner"), Arg.Is("repo"), 41, Arg.Any<string>(), Arg.Is<string?>(token => token == null), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task TwoTagsOfOneVersion_CheckAndDownloadTakeTheSameRelease()
        {
            Publishes(Release("cli-v1.2.3", assetId: 1), Release("cli-v1.2.3+build.5", assetId: 2));

            Version? version = await Service().GetLatestVersionAsync("owner/repo@cli-v");
            await Service().DownloadVersionAsync("owner/repo@cli-v", version!, "linux-arm64", _targetPath);

            Assert.Equal(new Version(1, 2, 3), version);
            await _apiClient.DidNotReceive().GetReleaseByTagAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Is("cli-v1.2.3+build.5"), Arg.Any<string?>(), Arg.Any<CancellationToken>());
            await _apiClient.Received(1).DownloadReleaseAssetAsync(Arg.Is("owner"), Arg.Is("repo"), 1, Arg.Any<string>(), Arg.Is<string?>(token => token == null), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task DownloadVersionAsync_NoReleaseOfThatVersionWithThePrefix_FailsNamingBoth()
        {
            TagsOnly("cli-v4.0.1");
            Publishes(Release("server-v4.0.1"), Release("cli-v4.1.0"));

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().DownloadVersionAsync("owner/repo@cli-v", new Version(4, 0, 1), "linux-arm64", _targetPath));

            Assert.Equal("No release of owner/repo tagged cli-v… is version 4.0.1; the highest is cli-v4.1.0.", exception.Message);
        }

        [Fact]
        public async Task DownloadVersionAsync_ThatVersionIsAPrerelease_FailsNamingTheHighestRelease()
        {
            Publishes(Release("cli-v4.1.0", prerelease: true), Release("cli-v4.0.0"));

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().DownloadVersionAsync("owner/repo@cli-v", new Version(4, 1, 0), "linux-arm64", _targetPath));

            Assert.Equal("No release of owner/repo tagged cli-v… is version 4.1.0; the highest is cli-v4.0.0.", exception.Message);
        }

        [Fact]
        public async Task DownloadVersionAsync_NoReleaseCarriesThePrefix_FailsNamingIt()
        {
            TagsOnly("cli-v4.0.1");
            Publishes(Release("cli-v4.1.0", prerelease: true));

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().DownloadVersionAsync("owner/repo@cli-v", new Version(4, 0, 1), "linux-arm64", _targetPath));

            Assert.Equal("No release of owner/repo is tagged cli-v… with a version (drafts and prereleases are not counted).", exception.Message);
        }

        [Fact]
        public async Task DownloadVersionAsync_NoAssetForThisMachine_SuggestsAPatternAfterThePrefix()
        {
            Publishes(new GithubRelease { TagName = "cli-v4.0.1", Assets = new[] { new GithubAsset { Name = "byteshelf-cli.zip" } } });

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().DownloadVersionAsync("owner/repo@cli-v", new Version(4, 0, 1), "linux-arm64", _targetPath));

            Assert.Contains("release cli-v4.0.1 of owner/repo is named", exception.Message);
            Assert.EndsWith("Pick one with the remote owner/repo@cli-v/<pattern>, where <pattern> is an asset name and * matches any text.", exception.Message);
        }
    }
}
