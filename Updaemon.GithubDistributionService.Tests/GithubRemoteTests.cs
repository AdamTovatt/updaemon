using Updaemon.Common.Utilities;
using Updaemon.GithubDistributionService.Models;

namespace Updaemon.GithubDistributionService.Tests
{
    public class GithubRemoteTests
    {
        [Theory]
        [InlineData("owner/repo", null, null)]
        [InlineData("/owner/repo/", null, null)]
        [InlineData("owner/repo/*.zip", null, "*.zip")]
        [InlineData("owner/repo@cli-v", "cli-v", null)]
        [InlineData("owner/repo@cli-v/byteshelf-cli-*.zip", "cli-v", "byteshelf-cli-*.zip")]
        public void Parse_EachForm_ReadsItsParts(string text, string? tagPrefix, string? assetPattern)
        {
            GithubRemote remote = GithubRemote.Parse(text);

            Assert.Equal("owner", remote.Owner);
            Assert.Equal("repo", remote.Repo);
            Assert.Equal(tagPrefix, remote.TagPrefix);
            Assert.Equal(assetPattern, remote.AssetPattern);
        }

        [Theory]
        [InlineData("owner/repo", "owner/repo")]
        [InlineData("owner/repo/*.zip", "owner/repo")]
        [InlineData("owner/repo@cli-v/*.zip", "owner/repo@cli-v")]
        public void ToString_IsTheRemoteWithoutItsPatternKeepingThePrefix(string text, string withoutPattern)
        {
            Assert.Equal(withoutPattern, GithubRemote.Parse(text).ToString());
        }

        [Fact]
        public void Parse_EmptyPrefix_IsRefused()
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => GithubRemote.Parse("owner/repo@/app.zip"));

            Assert.Equal("Invalid GitHub remote 'owner/repo@/app.zip': the tag prefix after @ is empty.", exception.Message);
        }

        [Theory]
        [InlineData("mineru-host")]
        [InlineData("owner/@cli-v")]
        [InlineData("owner//app.zip")]
        [InlineData("owner/repo/a/b")]
        public void Parse_NotAnAcceptedForm_SaysWhatIsExpected(string text)
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(() => GithubRemote.Parse(text));

            Assert.Equal(
                $"Invalid GitHub remote '{text}': expected owner/repo or owner/repo@<tag prefix>, either optionally followed by /<pattern>.",
                exception.Message);
        }

        [Fact]
        public void VersionOf_PrefixWithDigits_IsRemovedBeforeTheVersionIsRead()
        {
            GithubRemote remote = GithubRemote.Parse("owner/repo@s3-v");

            Assert.Equal(new Version(1, 2, 0), remote.VersionOf("s3-v1.2.0", new VersionParser()));
        }

        [Fact]
        public void VersionOf_TagWithoutThePrefix_IsNull()
        {
            GithubRemote remote = GithubRemote.Parse("owner/repo@cli-v");

            Assert.Null(remote.VersionOf("server-v4.0.1", new VersionParser()));
        }

        [Theory]
        [InlineData("client-v9.0.0")]
        [InlineData("cli-plugin-v2.0.0")]
        [InlineData("cli/v1.2.3")]
        public void VersionOf_TagWhoseVersionDoesNotFollowThePrefix_IsNull(string tag)
        {
            Assert.Null(GithubRemote.Parse("owner/repo@cli").VersionOf(tag, new VersionParser()));
        }

        [Theory]
        [InlineData("cli-v1.2.3rc1")]
        [InlineData("cli-v1.2.3.linux")]
        [InlineData("cli-v1.2.3_beta")]
        public void VersionOf_VersionNeitherEndingTheTagNorBeforeASuffix_IsNull(string tag)
        {
            Assert.Null(GithubRemote.Parse("owner/repo@cli-v").VersionOf(tag, new VersionParser()));
        }

        [Theory]
        [InlineData("cli-1.2.3")]
        [InlineData("cli-v1.2.3")]
        [InlineData("cli-v1_2_3")]
        public void VersionOf_VersionRightAfterThePrefix_IsRead(string tag)
        {
            Assert.Equal(new Version(1, 2, 3), GithubRemote.Parse("owner/repo@cli-").VersionOf(tag, new VersionParser()));
        }

        [Theory]
        [InlineData("cli-v1.2.3-rc.4")]
        [InlineData("cli-v1.2.3+build.5")]
        public void VersionOf_VersionWithASuffix_IsReadWithoutIt(string tag)
        {
            Assert.Equal(new Version(1, 2, 3), GithubRemote.Parse("owner/repo@cli-").VersionOf(tag, new VersionParser()));
        }

        [Fact]
        public void VersionOf_AnotherAppsTagGoingOnWithAVersion_IsReadOnlyToThatVersion()
        {
            // The limit the docs warn of: a prefix stopping short of its separator takes such a tag, but only
            // its leading version is read, never the digits after it (which would make 2.1.1.0.0).
            Assert.Equal(new Version(2, 1), GithubRemote.Parse("owner/repo@cli").VersionOf("cli2.1-v1.0.0", new VersionParser()));
        }

        [Fact]
        public void VersionOf_NoPrefix_ReadsTheWholeTag()
        {
            Assert.Equal(new Version(8, 16, 0), GithubRemote.Parse("curl/curl").VersionOf("curl-8_16_0", new VersionParser()));
        }
    }
}
