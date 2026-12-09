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
            ResolvedRelease? latest = await ResolveReleaseAsync(GithubRemote.Parse(serviceName), wanted: null, cancellationToken);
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

            // With a version wanted, the resolver throws rather than answer null. It stays one method taking
            // an optional version, as issue #29 settled, rather than split into a latest and a by-version lookup.
            GithubRelease release = (await ResolveReleaseAsync(remote, version, cancellationToken))!.Release;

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
        /// The release the remote names: without a prefix, the repository's latest (<see cref="ResolveLatestAsync"/>);
        /// with one, the highest version among the tags that carry it (<see cref="ResolveTaggedAsync"/>).
        /// Without <paramref name="wanted"/>, the version check's release; with it, the release of that version,
        /// so a download takes the release the version was read from and never rebuilds a tag.
        /// </summary>
        /// <returns>Null only without <paramref name="wanted"/>, when a remote without a prefix has no release of a readable version.</returns>
        /// <exception cref="InvalidOperationException">No release carries the prefix, or none is of <paramref name="wanted"/>.</exception>
        private async Task<ResolvedRelease?> ResolveReleaseAsync(GithubRemote remote, Version? wanted, CancellationToken cancellationToken) =>
            remote.TagPrefix == null
                ? await ResolveLatestAsync(remote, wanted, cancellationToken)
                : await ResolveTaggedAsync(remote, remote.TagPrefix, wanted, cancellationToken);

        /// <summary>The repository's latest release, when it is of <paramref name="wanted"/> or none is wanted.</summary>
        /// <exception cref="InvalidOperationException">
        /// A version is wanted that the latest release is not of: it moved on since the version was read, and
        /// the next update takes it.
        /// </exception>
        private async Task<ResolvedRelease?> ResolveLatestAsync(GithubRemote remote, Version? wanted, CancellationToken cancellationToken)
        {
            GithubRelease? latest = await _apiClient.GetLatestReleaseAsync(remote.Owner, remote.Repo, _githubToken, cancellationToken);
            ResolvedRelease? resolved = latest != null && remote.VersionOf(latest.TagName, _versionParser) is { } version
                ? new ResolvedRelease(latest, version)
                : null;
            if (wanted == null || resolved?.Version == wanted)
            {
                return resolved;
            }

            throw new InvalidOperationException(resolved == null
                ? $"{remote.Repository} has no release of version {wanted}."
                : $"The latest release of {remote.Repository} is now {resolved.Release.TagName}, not version {wanted}.");
        }

        /// <summary>
        /// The release of the highest version, or of <paramref name="wanted"/>, among the tags that carry the
        /// prefix (GitHub sends only those). Each candidate's release is fetched in turn, highest version first,
        /// passing over a tag with no published release or with a prerelease.
        /// </summary>
        /// <exception cref="InvalidOperationException">No release carries the prefix, or none is of <paramref name="wanted"/>.</exception>
        private async Task<ResolvedRelease> ResolveTaggedAsync(GithubRemote remote, string prefix, Version? wanted, CancellationToken cancellationToken)
        {
            List<TaggedVersion> tagged = new List<TaggedVersion>();
            foreach (string tag in await _apiClient.GetMatchingTagsAsync(remote.Owner, remote.Repo, prefix, _githubToken, cancellationToken))
            {
                if (remote.VersionOf(tag, _versionParser) is { } version)
                {
                    tagged.Add(new TaggedVersion(tag, version));
                }
            }

            tagged = tagged.OrderByDescending(candidate => candidate.Version).ToList();
            ResolvedRelease? found = await FirstPublishedAsync(remote, tagged.Where(candidate => wanted == null || candidate.Version == wanted), cancellationToken);
            if (found != null)
            {
                return found;
            }

            // Only on the way to an error: the highest release there is, to name beside the version wanted.
            ResolvedRelease? highest = wanted == null
                ? null
                : await FirstPublishedAsync(remote, tagged.Where(candidate => candidate.Version != wanted), cancellationToken);
            throw new InvalidOperationException(highest == null
                ? $"No release of {remote.Repository} is tagged {prefix}… with a version (drafts and prereleases are not counted)."
                : $"No release of {remote.Repository} tagged {prefix}… is version {wanted}; the highest is {highest.Release.TagName}.");
        }

        /// <summary>The release of the first of <paramref name="tagged"/> that has a published release that is not a prerelease.</summary>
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

