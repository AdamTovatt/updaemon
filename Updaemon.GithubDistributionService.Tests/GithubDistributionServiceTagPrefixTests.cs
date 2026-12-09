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

        private readonly string _targetPath = Path.Combine(Path.GetTempPath(), $"github-prefix-{Guid.NewGuid():N}");

        public void Dispose()
        {
            if (Directory.Exists(_targetPath))
            {
                Directory.Delete(_targetPath, recursive: true);
            }
        }

        private GithubDistributionService Service() =>
            new GithubDistributionService(_apiClient, new VersionParser(), Substitute.For<IDownloadPostProcessor>());

        private static GithubRelease Release(string tag, long assetId = 0, bool draft = false, bool prerelease = false) =>
            new GithubRelease
            {
                TagName = tag,
                Draft = draft,
                Prerelease = prerelease,
                Assets = new[] { new GithubAsset { Id = assetId, Name = "byteshelf-cli-linux-arm64.zip" } },
            };

        private void Lists(params GithubRelease[] releases) =>
            _apiClient.GetReleasesAsync("owner", "repo", null, Arg.Any<CancellationToken>()).Returns(releases);

        [Fact]
        public async Task GetLatestVersionAsync_LatestIsAnotherApps_TakesTheHighestVersionWithThePrefix()
        {
            Lists(Release("server-v9.0.0"), Release("cli-v4.0.1"), Release("cli-v4.10.0"), Release("cli-v4.2.0"));

            Version? version = await Service().GetLatestVersionAsync("owner/repo@cli-v");

            Assert.Equal(new Version(4, 10, 0), version);
        }

        [Fact]
        public async Task GetLatestVersionAsync_AnotherAppsTagStartingWithThePrefix_IsNotTaken()
        {
            Lists(Release("cli-plugin-v2.0.0"), Release("cli-v1.0.0"));

            Assert.Equal(new Version(1, 0, 0), await Service().GetLatestVersionAsync("owner/repo@cli-"));
        }

        [Fact]
        public async Task GetLatestVersionAsync_PrefixWithDigits_DoesNotReadThemAsTheVersion()
        {
            Lists(Release("s3-v1.2.0"));

            Assert.Equal(new Version(1, 2, 0), await Service().GetLatestVersionAsync("owner/repo@s3-v"));
        }

        [Fact]
        public async Task GetLatestVersionAsync_DraftsAndPrereleases_AreSkipped()
        {
            Lists(Release("cli-v5.0.0", draft: true), Release("cli-v4.2.0", prerelease: true), Release("cli-v4.0.0"));

            Assert.Equal(new Version(4, 0, 0), await Service().GetLatestVersionAsync("owner/repo@cli-v"));
        }

        [Fact]
        public async Task GetLatestVersionAsync_NoReleaseCarriesThePrefix_FailsNamingIt()
        {
            Lists(Release("server-v9.0.0"), Release("cli-v5.0.0", draft: true));

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().GetLatestVersionAsync("owner/repo@cli-v"));

            Assert.Equal("No release of owner/repo is tagged cli-v… with a version (drafts and prereleases are not counted).", exception.Message);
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
            Lists(Release("server-v9.0.0", assetId: 90), Release("cli-v4.1.0", assetId: 410), older);

            await Service().DownloadVersionAsync("owner/repo@cli-v/byteshelf-cli.zip", new Version(4, 0, 1), "linux-arm64", _targetPath);

            await _apiClient.Received(1).DownloadReleaseAssetAsync(Arg.Is("owner"), Arg.Is("repo"), 41, Arg.Any<string>(), Arg.Is<string?>(token => token == null), Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task DownloadVersionAsync_NoReleaseOfThatVersionWithThePrefix_FailsNamingBoth()
        {
            Lists(Release("server-v4.0.1"), Release("cli-v4.1.0"));

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().DownloadVersionAsync("owner/repo@cli-v", new Version(4, 0, 1), "linux-arm64", _targetPath));

            Assert.Equal("No release of owner/repo tagged cli-v… is version 4.0.1; the highest is cli-v4.1.0.", exception.Message);
        }

        [Fact]
        public async Task DownloadVersionAsync_NoAssetForThisMachine_SuggestsAPatternAfterThePrefix()
        {
            Lists(new GithubRelease { TagName = "cli-v4.0.1", Assets = new[] { new GithubAsset { Name = "byteshelf-cli.zip" } } });

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => Service().DownloadVersionAsync("owner/repo@cli-v", new Version(4, 0, 1), "linux-arm64", _targetPath));

            Assert.Contains("release cli-v4.0.1 of owner/repo is named", exception.Message);
            Assert.EndsWith("Pick one with the remote owner/repo@cli-v/<pattern>, where <pattern> is an asset name and * matches any text.", exception.Message);
        }
    }
}
