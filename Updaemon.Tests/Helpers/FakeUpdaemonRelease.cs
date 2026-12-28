using System.Security.Cryptography;
using System.Text;
using Updaemon.Configuration;
using Updaemon.Services;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// What GitHub serves for an updaemon release, as release.yml publishes it: a build per runtime identifier and the
    /// SHA256SUMS listing them, each at the address updaemon downloads it from, and <see cref="LatestUrl"/> redirecting to
    /// the release's page. At any other address there is nothing. <see cref="GitHubUpdaemonReleases"/> reads it through
    /// <see cref="FakeGitHub"/>, install.sh through <see cref="InstallScript"/>'s curl stub. A test breaks the release by
    /// changing <see cref="Content"/>, <see cref="Redirects"/> or <see cref="Latest"/>, or with <see cref="Unlist"/>.
    /// </summary>
    public sealed class FakeUpdaemonRelease
    {
        /// <summary>Where GitHub redirects to the latest release's page.</summary>
        public const string LatestUrl = $"{GitHubUpdaemonReleases.ReleasesUrl}/latest";

        /// <summary>The runtime identifiers release.yml builds updaemon for.</summary>
        public static IReadOnlyList<string> RuntimeIdentifiers { get; } = new[] { "linux-arm64", "linux-x64", "osx-arm64" };

        /// <summary>What a release's page holds: nothing reads it, only where it is.</summary>
        private const string ReleasePage = "<html>release</html>";

        /// <summary>The builds SHA256SUMS lists, as they were published.</summary>
        private readonly Dictionary<string, string> _listed;

        public FakeUpdaemonRelease(UpdaemonVersion version, IReadOnlyDictionary<string, string> buildsByRuntimeIdentifier)
        {
            Version = version;
            Latest = $"{GitHubUpdaemonReleases.ReleasesUrl}/tag/v{version}";
            _listed = new Dictionary<string, string>(buildsByRuntimeIdentifier);
            foreach ((string runtimeIdentifier, string build) in buildsByRuntimeIdentifier)
            {
                Content[BuildUrl(runtimeIdentifier)] = build;
            }

            WriteSums();
        }

        /// <summary>
        /// Release <paramref name="version"/> with a build for each of <see cref="RuntimeIdentifiers"/>: <paramref name="build"/>
        /// for <paramref name="runtimeIdentifier"/>, and, for the others, a build that does not run as this version here, as
        /// another platform's does not.
        /// </summary>
        public static FakeUpdaemonRelease Of(UpdaemonVersion version, string runtimeIdentifier, string build) =>
            new FakeUpdaemonRelease(version, RuntimeIdentifiers.ToDictionary(
                rid => rid,
                rid => rid == runtimeIdentifier ? build : FakeUpdaemonBuild.Script(UpdaemonVersion.Of(0, 0, 0))));

        public UpdaemonVersion Version { get; }

        /// <summary>What is at each address that answers.</summary>
        public Dictionary<string, string> Content { get; } = new Dictionary<string, string>();

        /// <summary>Where each address that redirects leads.</summary>
        public Dictionary<string, string> Redirects { get; } = new Dictionary<string, string>();

        /// <summary>
        /// Where <see cref="LatestUrl"/> redirects: the release's page, <c>.../releases/tag/v1.2.0</c>, unless a test says
        /// otherwise. GitHub has a page wherever it redirects to, so setting it puts one there.
        /// </summary>
        public string Latest
        {
            get => Redirects[LatestUrl];
            set
            {
                Redirects[LatestUrl] = value;
                Content[value] = ReleasePage;
            }
        }

        /// <summary>The address of SHA256SUMS, beside the builds: every build's address says where, so any runtime identifier does.</summary>
        public string SumsUrl => ReleaseChecksums.BesideAsset(new Uri(BuildUrl("any"))).ToString();

        /// <summary>The address of updaemon's build for <paramref name="runtimeIdentifier"/>.</summary>
        public string BuildUrl(string runtimeIdentifier) =>
            GitHubUpdaemonReleases.AssetUrl(Version, GitHubUpdaemonReleases.UpdaemonAssetName, runtimeIdentifier);

        /// <summary>The name SHA256SUMS lists the build for <paramref name="runtimeIdentifier"/> by: the last part of its address.</summary>
        public string AssetName(string runtimeIdentifier) => Path.GetFileName(new Uri(BuildUrl(runtimeIdentifier)).LocalPath);

        /// <summary>Leaves the build for <paramref name="runtimeIdentifier"/> out of SHA256SUMS; the build is still there.</summary>
        public void Unlist(string runtimeIdentifier)
        {
            Assert.True(_listed.Remove(runtimeIdentifier), $"SHA256SUMS lists no build for {runtimeIdentifier}.");
            WriteSums();
        }

        /// <summary>
        /// Writes SHA256SUMS as release.yml does, with <c>sha256sum *</c>: in the order the shell lists the names, lowercase hex,
        /// two spaces, a bare name.
        /// </summary>
        private void WriteSums()
        {
            Content[SumsUrl] = string.Concat(_listed
                .Select(build => (Name: AssetName(build.Key), Sum: Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(build.Value)))))
                .OrderBy(line => line.Name, StringComparer.Ordinal)
                .Select(line => $"{line.Sum}  {line.Name}\n"));
        }
    }
}
