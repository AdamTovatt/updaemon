using Updaemon.Common;
using Updaemon.Common.Models;
using Updaemon.Common.Utilities;
using Updaemon.GithubDistributionService.Interfaces;
using Updaemon.GithubDistributionService.Models;

namespace Updaemon.GithubDistributionService
{
    /// <summary>
    /// Distribution service that retrieves versioned releases from GitHub.
    /// </summary>
    public class GithubDistributionService : IDistributionService
    {
        private readonly IGithubApiClient _apiClient;
        private readonly IVersionParser _versionParser;
        private readonly IDownloadPostProcessor _postProcessor;
        private string? _githubToken;

        public GithubDistributionService(
            IGithubApiClient apiClient,
            IVersionParser versionParser,
            IDownloadPostProcessor postProcessor)
        {
            _apiClient = apiClient;
            _versionParser = versionParser;
            _postProcessor = postProcessor;
        }

        public DistributionServiceInformation GetServiceInformation()
        {
            return new DistributionServiceInformation
            {
                FullName = "GitHub Releases",
                DefaultAlias = "github",
                Description = "Distribution service that uses GitHub Releases.",
                Version = typeof(GithubDistributionService).Assembly.GetName().Version!.ToString(3),
                Secrets = new List<DistributionSecretInfo>
                {
                    new DistributionSecretInfo
                    {
                        Name = GitHubAccess.TokenSecret,
                        IsRequired = false,
                        Description = "GitHub personal access token. Required for private repositories and to avoid rate limiting."
                    }
                }
            };
        }

        public Task InitializeAsync(SecretCollection secrets, CancellationToken cancellationToken = default)
        {
            _githubToken = secrets.GetValueIgnoreCase(GitHubAccess.TokenSecret);
            return Task.CompletedTask;
        }

        public async Task<Version?> GetLatestVersionAsync(string serviceName, CancellationToken cancellationToken = default)
        {
            ResolvedRelease? latest = await LatestAsync(GithubRemote.Parse(serviceName), cancellationToken);
            return latest?.Version;
        }

        public async Task<DownloadResult> DownloadVersionAsync(
            string serviceName,
            Version version,
            string runtimeIdentifier,
            string targetPath,
            CancellationToken cancellationToken = default)
        {
            GithubRemote remote = GithubRemote.Parse(serviceName);

            GithubRelease release = (await ReleaseOfAsync(remote, version, cancellationToken)).Release;

            ReleaseAssets<GithubAsset> assets = new ReleaseAssets<GithubAsset>(
                $"release {release.TagName} of {remote.Repository}",
                remote.ToString(),
                release.Assets,
                asset => asset.Name,
                (asset, token) => _apiClient.ReadReleaseAssetTextAsync(remote.Owner, remote.Repo, asset.Id, _githubToken, token),
                (asset, filePath, token) => _apiClient.DownloadReleaseAssetAsync(remote.Owner, remote.Repo, asset.Id, filePath, _githubToken, token),
                _postProcessor);
            return await assets.DownloadAsync(remote.AssetPattern, runtimeIdentifier, targetPath, cancellationToken);
        }

        /// <summary>A release and the version it is of.</summary>
        private sealed record ResolvedRelease(GithubRelease Release, Version Version);

        /// <summary>A tag that carries the remote's prefix, and the version it names.</summary>
        private sealed record TaggedVersion(string Tag, Version Version);

        /// <summary>
        /// The release the version check reads: without a prefix, the one GitHub marks Latest; with one, the
        /// release of the highest version among the tags that carry it.
        /// </summary>
        /// <returns>Null when there is no such release, which the version check reports as no version.</returns>
        private async Task<ResolvedRelease?> LatestAsync(GithubRemote remote, CancellationToken cancellationToken) =>
            remote.TagPrefix == null
                ? await MarkedLatestAsync(remote, cancellationToken)
                : await FirstPublishedAsync(remote, await TaggedVersionsAsync(remote, remote.TagPrefix, cancellationToken), cancellationToken);

        /// <summary>
        /// The release of <paramref name="version"/>, from the same candidates <see cref="LatestAsync"/> reads,
        /// so a download takes the release the version was read from and never rebuilds a tag.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// No release is of <paramref name="version"/>: for a remote without a prefix, its latest release moved
        /// on since the version was read, and the next update takes it.
        /// </exception>
        private async Task<ResolvedRelease> ReleaseOfAsync(GithubRemote remote, Version version, CancellationToken cancellationToken) =>
            remote.TagPrefix == null
                ? await MarkedLatestOfAsync(remote, version, cancellationToken)
                : await TaggedReleaseOfAsync(remote, remote.TagPrefix, version, cancellationToken);

        /// <summary>The release GitHub marks Latest, which must be of <paramref name="version"/>.</summary>
        /// <exception cref="InvalidOperationException">It is not: it moved on since the version was read, and the next update takes it.</exception>
        private async Task<ResolvedRelease> MarkedLatestOfAsync(GithubRemote remote, Version version, CancellationToken cancellationToken)
        {
            ResolvedRelease? latest = await MarkedLatestAsync(remote, cancellationToken);
            if (latest != null && latest.Version == version)
            {
                return latest;
            }

            throw new InvalidOperationException(latest == null
                ? $"{remote.Repository} has no release of version {version}."
                : $"The latest release of {remote.Repository} is now {latest.Release.TagName}, not version {version}.");
        }

        /// <summary>
        /// The release of <paramref name="version"/> among the tags that carry the prefix. Of several tags of
        /// that version (a suffix is not part of it), the first is taken, in the order the version check reads them.
        /// </summary>
        /// <exception cref="InvalidOperationException">No tag of that version has a published release that is not a prerelease.</exception>
        private async Task<ResolvedRelease> TaggedReleaseOfAsync(GithubRemote remote, string prefix, Version version, CancellationToken cancellationToken)
        {
            IReadOnlyList<TaggedVersion> tagged = await TaggedVersionsAsync(remote, prefix, cancellationToken);
            ResolvedRelease? found = await FirstPublishedAsync(remote, tagged.Where(candidate => candidate.Version == version), cancellationToken);
            if (found != null)
            {
                return found;
            }

            // Only on the way to an error: the highest release there is, to name beside the version wanted.
            ResolvedRelease? highest = await FirstPublishedAsync(remote, tagged.Where(candidate => candidate.Version != version), cancellationToken);
            throw new InvalidOperationException(highest == null
                ? $"No release of {remote.Repository} is tagged {prefix}… with a version (drafts and prereleases are not counted)."
                : $"No release of {remote.Repository} tagged {prefix}… is version {version}; the highest is {highest.Release.TagName}.");
        }

        /// <summary>The release GitHub marks Latest; null when there is none, or its tag names no version.</summary>
        private async Task<ResolvedRelease?> MarkedLatestAsync(GithubRemote remote, CancellationToken cancellationToken)
        {
            GithubRelease? latest = await _apiClient.GetLatestReleaseAsync(remote.Owner, remote.Repo, _githubToken, cancellationToken);
            return latest != null && remote.VersionOf(latest.TagName, _versionParser) is { } version
                ? new ResolvedRelease(latest, version)
                : null;
        }

        /// <summary>The tags that carry the prefix (GitHub sends only those) and name a version, highest version first.</summary>
        private async Task<IReadOnlyList<TaggedVersion>> TaggedVersionsAsync(GithubRemote remote, string prefix, CancellationToken cancellationToken)
        {
            List<TaggedVersion> tagged = new List<TaggedVersion>();
            foreach (string tag in await _apiClient.GetMatchingTagsAsync(remote.Owner, remote.Repo, prefix, _githubToken, cancellationToken))
            {
                if (remote.VersionOf(tag, _versionParser) is { } version)
                {
                    tagged.Add(new TaggedVersion(tag, version));
                }
            }

            // A stable sort: tags of one version keep GitHub's order, so the check and the download take the same.
            return tagged.OrderByDescending(candidate => candidate.Version).ToList();
        }

        /// <summary>
        /// The release of the first of <paramref name="tagged"/> that has a published release that is not a
        /// prerelease: each is fetched in turn, so a tag with no release or with a prerelease is passed over.
        /// </summary>
        private async Task<ResolvedRelease?> FirstPublishedAsync(GithubRemote remote, IEnumerable<TaggedVersion> tagged, CancellationToken cancellationToken)
        {
            foreach (TaggedVersion candidate in tagged)
            {
                // A tag's release is never a draft: GitHub serves drafts by no tag.
                GithubRelease? release = await _apiClient.GetReleaseByTagAsync(remote.Owner, remote.Repo, candidate.Tag, _githubToken, cancellationToken);
                if (release is { Prerelease: false })
                {
                    return new ResolvedRelease(release, candidate.Version);
                }
            }

            return null;
        }
    }
}

