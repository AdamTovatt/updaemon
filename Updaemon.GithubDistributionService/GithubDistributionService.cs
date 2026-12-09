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

        /// <summary>
        /// The release the remote names. Its candidates are the repository's latest release, or with a tag
        /// prefix, every release that is neither a draft nor a prerelease and whose tag starts with it.
        /// Without <paramref name="wanted"/>, the candidate of the highest version; with it, the candidate of
        /// that version, so a download takes the release the version was read from and never rebuilds a tag.
        /// </summary>
        /// <returns>Null only without <paramref name="wanted"/>, when a remote without a prefix has no release of a readable version.</returns>
        /// <exception cref="InvalidOperationException">
        /// No release carries the prefix, or no candidate is of <paramref name="wanted"/>: for a remote without
        /// a prefix, its latest release moved on since the version was read, and the next update takes it.
        /// </exception>
        private async Task<ResolvedRelease?> ResolveReleaseAsync(GithubRemote remote, Version? wanted, CancellationToken cancellationToken)
        {
            IReadOnlyList<ResolvedRelease> candidates = await CandidatesAsync(remote, cancellationToken);
            // Releases are listed by creation date, so every page is read to find the highest version, by the
            // version check and again by the download: keeping the list between two plugin calls would need
            // state across them, for the requests of a long release history (the README says to set a token).
            ResolvedRelease? best = candidates.MaxBy(candidate => candidate.Version);
            if (best == null && remote.TagPrefix != null)
            {
                throw new InvalidOperationException(
                    $"No release of {remote.Repository} is tagged {remote.TagPrefix}… with a version (drafts and prereleases are not counted).");
            }

            if (wanted == null)
            {
                return best;
            }

            return candidates.FirstOrDefault(candidate => candidate.Version == wanted)
                ?? throw new InvalidOperationException(
                    (remote.TagPrefix, best) switch
                    {
                        // With a prefix, no candidate at all already failed above.
                        (_, null) => $"{remote.Repository} has no release of version {wanted}.",
                        (null, { } latest) => $"The latest release of {remote.Repository} is now {latest.Release.TagName}, not version {wanted}.",
                        (_, { } highest) => $"No release of {remote.Repository} tagged {remote.TagPrefix}… is version {wanted}; the highest is {highest.Release.TagName}.",
                    });
        }

        private async Task<IReadOnlyList<ResolvedRelease>> CandidatesAsync(GithubRemote remote, CancellationToken cancellationToken)
        {
            IEnumerable<GithubRelease> releases;
            if (remote.TagPrefix == null)
            {
                GithubRelease? latest = await _apiClient.GetLatestReleaseAsync(remote.Owner, remote.Repo, _githubToken, cancellationToken);
                releases = latest == null ? Array.Empty<GithubRelease>() : new[] { latest };
            }
            else
            {
                releases = (await _apiClient.GetReleasesAsync(remote.Owner, remote.Repo, _githubToken, cancellationToken))
                    .Where(release => !release.Draft && !release.Prerelease);
            }

            List<ResolvedRelease> candidates = new List<ResolvedRelease>();
            foreach (GithubRelease release in releases)
            {
                Version? version = remote.VersionOf(release.TagName, _versionParser);
                if (version != null)
                {
                    candidates.Add(new ResolvedRelease(release, version));
                }
            }

            return candidates;
        }
    }
}

