using Updaemon.Common;
using Updaemon.Common.Utilities;
using Updaemon.GithubDistributionService.Interfaces;
using Updaemon.GithubDistributionService.Models;

namespace Updaemon.GithubDistributionService.Tests
{
    public class GithubDistributionServiceTests
    {
        [Fact]
        public async Task InitializeAsync_WithNoSecrets_DoesNotThrow()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);

            await service.InitializeAsync(new SecretCollection(new Dictionary<string, string>()));

            // Should complete without throwing
        }

        [Fact]
        public async Task InitializeAsync_WithGithubToken_ParsesToken()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);
            SecretCollection secrets = SecretCollection.FromString("githubToken=test-token-123\napiKey=other-value");

            await service.InitializeAsync(secrets);

            // Token should be used in subsequent calls - we'll verify this indirectly
        }

        [Fact]
        public async Task GetLatestVersionAsync_WithValidRelease_ReturnsVersion()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubRelease release = new GithubRelease
            {
                TagName = "v1.2.3",
                Assets = new[] { new GithubAsset { Name = "app.zip", BrowserDownloadUrl = "https://example.com/app.zip" } },
            };
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns(release);
            versionParser.Parse("v1.2.3").Returns(new Version(1, 2, 3));
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);

            Version? result = await service.GetLatestVersionAsync("owner/repo");

            Assert.NotNull(result);
            Assert.Equal(new Version(1, 2, 3), result);
        }

        [Fact]
        public async Task GetLatestVersionAsync_IgnoresFilenamePattern()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubRelease release = new GithubRelease
            {
                TagName = "v1.2.3",
                Assets = new[]
                {
                    new GithubAsset { Name = "linux-arm.zip", BrowserDownloadUrl = "https://example.com/linux-arm.zip" },
                    new GithubAsset { Name = "linux-x64.zip", BrowserDownloadUrl = "https://example.com/linux-x64.zip" },
                },
            };
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns(release);
            versionParser.Parse("v1.2.3").Returns(new Version(1, 2, 3));
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);

            // Even with pattern, GetLatestVersion just returns version from tag
            Version? result = await service.GetLatestVersionAsync("owner/repo/*.zip");

            Assert.NotNull(result);
            Assert.Equal(new Version(1, 2, 3), result);
        }

        [Fact]
        public async Task GetLatestVersionAsync_NoReleaseFound_ReturnsNull()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns((GithubRelease?)null);
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);

            Version? result = await service.GetLatestVersionAsync("owner/repo");

            Assert.Null(result);
        }

        [Fact]
        public async Task DownloadVersionAsync_WithWildcardPattern_DownloadsMatchingAsset()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubRelease release = new GithubRelease
            {
                TagName = "v1.2.3",
                Assets = new[]
                {
                    new GithubAsset { Id = 101, Name = "app-linux-arm.zip", BrowserDownloadUrl = "https://example.com/app-linux-arm.zip" },
                    new GithubAsset { Id = 102, Name = "app-linux-x64.zip", BrowserDownloadUrl = "https://example.com/app-linux-x64.zip" },
                    new GithubAsset { Id = 103, Name = "app-windows.zip", BrowserDownloadUrl = "https://example.com/app-windows.zip" },
                },
            };
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns(release);
            versionParser.Parse("v1.2.3").Returns(new Version(1, 2, 3));
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);
            string targetPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

            await service.DownloadVersionAsync("owner/repo/*-linux-arm.zip", new Version(1, 2, 3), "linux-x64", targetPath);

            await apiClient.Received(1).DownloadReleaseAssetAsync(
                Arg.Is<string>(value => value == "owner"),
                Arg.Is<string>(value => value == "repo"),
                Arg.Is<long>(value => value == 101),
                Arg.Any<string>(),
                Arg.Is<string?>(token => token == null),
                Arg.Any<CancellationToken>());
        }

        [Fact]
        public async Task DownloadVersionAsync_WithoutPatternAndNoBuildForTheRuntime_ListsAssetsOnePerLine()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubRelease release = new GithubRelease
            {
                TagName = "v0.1.1",
                Assets = new[]
                {
                    new GithubAsset { Name = "MinerUHost-linux-arm64-framework-dependent.zip" },
                    new GithubAsset { Name = "MinerUHost-linux-arm64-self-contained.zip" },
                },
            };
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns(release);
            versionParser.Parse("v0.1.1").Returns(new Version(0, 1, 1));
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadVersionAsync("owner/repo", new Version(0, 1, 1), "linux-arm64", "/tmp/test"));

            Assert.Equal(
                "No asset in the release v0.1.1 of owner/repo is named *-linux-arm64.zip, *-linux-arm64.tar.gz or *-linux-arm64, the build for this machine. Its assets:\n" +
                "  MinerUHost-linux-arm64-framework-dependent.zip\n" +
                "  MinerUHost-linux-arm64-self-contained.zip\n" +
                "Pick one with the remote owner/repo/<pattern>, where <pattern> is an asset name and * matches any text.",
                exception.Message);
        }

        [Fact]
        public async Task GetLatestVersionAsync_RemoteWithoutRepo_IsRefused()
        {
            GithubDistributionService service = new GithubDistributionService(
                Substitute.For<IGithubApiClient>(), Substitute.For<IVersionParser>(), Substitute.For<IDownloadPostProcessor>());

            // What the message says is GithubRemoteTests'.
            await Assert.ThrowsAsync<ArgumentException>(() => service.GetLatestVersionAsync("mineru-host"));
        }

        [Fact]
        public async Task DownloadVersionAsync_LatestMovedOn_FailsNamingBoth()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns(new GithubRelease { TagName = "v1.3.0" });
            GithubDistributionService service = new GithubDistributionService(apiClient, new VersionParser(), Substitute.For<IDownloadPostProcessor>());

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadVersionAsync("owner/repo", new Version(1, 2, 3), "linux-arm64", "/tmp/test"));

            Assert.Equal("The latest release of owner/repo is now v1.3.0, not version 1.2.3.", exception.Message);
            await apiClient.DidNotReceiveWithAnyArgs().DownloadReleaseAssetAsync(default!, default!, default, default!, default);
        }

        [Fact]
        public async Task DownloadVersionAsync_NoRelease_FailsNamingTheVersion()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns((GithubRelease?)null);
            GithubDistributionService service = new GithubDistributionService(apiClient, new VersionParser(), Substitute.For<IDownloadPostProcessor>());

            InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.DownloadVersionAsync("owner/repo", new Version(1, 2, 3), "linux-arm64", "/tmp/test"));

            Assert.Equal("owner/repo has no release of version 1.2.3.", exception.Message);
        }

        [Fact]
        public async Task CheckAndDownload_ReadTheLatestReleaseAndNeverTheTags()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            apiClient.GetLatestReleaseAsync("owner", "repo", null, Arg.Any<CancellationToken>())
                .Returns(new GithubRelease { TagName = "v1.2.3", Assets = new[] { new GithubAsset { Id = 5, Name = "app-linux-arm64.zip" } } });
            GithubDistributionService service = new GithubDistributionService(apiClient, new VersionParser(), Substitute.For<IDownloadPostProcessor>());
            string targetPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());

            Version? version = await service.GetLatestVersionAsync("owner/repo");
            await service.DownloadVersionAsync("owner/repo", version!, "linux-arm64", targetPath);

            Assert.Equal(new Version(1, 2, 3), version);
            await apiClient.Received(1).DownloadReleaseAssetAsync(Arg.Is("owner"), Arg.Is("repo"), 5, Arg.Any<string>(), Arg.Is<string?>(token => token == null), Arg.Any<CancellationToken>());
            await apiClient.DidNotReceiveWithAnyArgs().GetMatchingTagsAsync(default!, default!, default!, default);
        }

        [Fact]
        public async Task InitializeAsync_WithGithubToken_UsesTokenInApiCalls()
        {
            IGithubApiClient apiClient = Substitute.For<IGithubApiClient>();
            IVersionParser versionParser = Substitute.For<IVersionParser>();
            IDownloadPostProcessor postProcessor = Substitute.For<IDownloadPostProcessor>();
            GithubRelease release = new GithubRelease
            {
                TagName = "v1.2.3",
                Assets = new[] { new GithubAsset { Name = "app.zip", BrowserDownloadUrl = "https://example.com/app.zip" } },
            };
            apiClient.GetLatestReleaseAsync("owner", "repo", "test-token", Arg.Any<CancellationToken>())
                .Returns(release);
            versionParser.Parse("v1.2.3").Returns(new Version(1, 2, 3));
            GithubDistributionService service = new GithubDistributionService(apiClient, versionParser, postProcessor);

            await service.InitializeAsync(SecretCollection.FromString("githubToken=test-token"));
            Version? result = await service.GetLatestVersionAsync("owner/repo");

            Assert.NotNull(result);
            await apiClient.Received(1).GetLatestReleaseAsync("owner", "repo", "test-token", Arg.Any<CancellationToken>());
        }
    }
}
