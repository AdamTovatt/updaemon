using System.Net;
using Updaemon.Common.Utilities;
using Updaemon.Configuration;
using Updaemon.Services;
using Updaemon.Tests.Helpers;

namespace Updaemon.Tests.Services
{
    public class GitHubUpdaemonReleasesTests
    {
        private const string Platform = "linux-arm64";

        private static readonly UpdaemonVersion Version = UpdaemonVersion.Of(1, 2, 0);

        /// <summary>Release 1.2.0, with <paramref name="build"/> for this machine.</summary>
        private static FakeUpdaemonRelease Release(string build = "binary") => FakeUpdaemonRelease.Of(Version, Platform, build);

        private static GitHubUpdaemonReleases Releasing(FakeGitHub github)
        {
            HttpClient client = new HttpClient(github);
            return new GitHubUpdaemonReleases(client, new ReleaseChecksums(client), new HostPlatform(false, Platform));
        }

        [Theory]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/v1.2.0", "1.2.0")]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/v1.3", null)]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/v1.3.0.0", null)]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases", null)]
        [InlineData("https://github.com/AdamTovatt/updaemon/releases/tag/nightly", null)]
        public async Task GetLatestVersionAsync_AddressAfterTheLatestRedirect_ReadsOnlyAThreeNumberTag(string url, string? expected)
        {
            FakeUpdaemonRelease release = Release();
            release.Latest = url;

            UpdaemonVersion? latest = await Releasing(new FakeGitHub(release)).GetLatestVersionAsync();

            Assert.Equal(expected, latest?.ToString());
        }

        [Fact]
        public async Task DownloadAsync_ReleaseHasThisMachinesBuild_WritesIt()
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                string destination = temp.GetFullPath("updaemon");

                await Releasing(new FakeGitHub(Release())).DownloadAsync(Version, destination);

                Assert.Equal("binary", File.ReadAllText(destination));
            }
        }

        /// <summary>Downloading from <paramref name="release"/> is refused, saying <paramref name="expected"/>; true when the build was downloaded first.</summary>
        private static async Task<bool> AssertRefusedAsync(FakeUpdaemonRelease release, string expected)
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                FakeGitHub github = new FakeGitHub(release);

                ChecksumException exception = await Assert.ThrowsAsync<ChecksumException>(() => Releasing(github).DownloadAsync(Version, temp.GetFullPath("updaemon")));

                Assert.Equal(expected, exception.Message);
                return github.Requested.Contains(release.BuildUrl(Platform));
            }
        }

        [Fact]
        public async Task DownloadAsync_BuildDoesNotMatchItsSha256_IsRefusedOnceDownloaded()
        {
            FakeUpdaemonRelease release = Release();
            release.Content[release.BuildUrl(Platform)] = "tampered";

            Assert.True(await AssertRefusedAsync(release, "Updaemon-linux-arm64 does not match its SHA-256 in SHA256SUMS; the download is corrupt or was tampered with."));
        }

        [Fact]
        public async Task DownloadAsync_ReleaseHasNoSha256Sums_IsRefusedWithoutDownloading()
        {
            FakeUpdaemonRelease release = Release();
            release.Content.Remove(release.SumsUrl);

            Assert.False(await AssertRefusedAsync(release, "Updaemon-linux-arm64 cannot be verified: its release has no SHA256SUMS."));
        }

        [Fact]
        public async Task DownloadAsync_Sha256SumsHasNoLineForThisMachine_IsRefusedWithoutDownloading()
        {
            FakeUpdaemonRelease release = Release();
            release.Unlist(Platform);

            Assert.False(await AssertRefusedAsync(release, "SHA256SUMS has no '<sha-256>  Updaemon-linux-arm64' line, so Updaemon-linux-arm64 cannot be verified."));
        }

        [SkippableFact]
        public async Task DownloadAsync_DiskFull_SaysSoNamingThePath()
        {
            // Every write to /dev/full fails as on a full disk.
            Skip.IfNot(File.Exists("/dev/full"), "No /dev/full on this system.");
            // Larger than the file's write buffer, so the write fails while copying, as a real build's does.
            FakeGitHub github = new FakeGitHub(Release(new string('x', 1024 * 1024)));

            // /dev/full is shared by the whole machine: another test run may have it open like the download does.
            using (FileStream otherRun = new FileStream("/dev/full", FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                IOException exception = await Assert.ThrowsAsync<IOException>(() => Releasing(github).DownloadAsync(Version, "/dev/full"));

                Assert.Contains("No space left on device", exception.Message);
                Assert.Contains("/dev/full", exception.Message);
            }
        }

        [Fact]
        public async Task DownloadAsync_ReleaseHasNoBuildForThisMachine_Throws()
        {
            using (TempFileHelper temp = new TempFileHelper())
            {
                string destination = temp.GetFullPath("updaemon");
                FakeUpdaemonRelease release = Release();
                release.Content.Remove(release.BuildUrl(Platform));

                HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(() => Releasing(new FakeGitHub(release)).DownloadAsync(Version, destination));

                Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
                Assert.False(File.Exists(destination));
            }
        }
    }
}
