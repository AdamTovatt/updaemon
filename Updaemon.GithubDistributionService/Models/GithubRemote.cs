using System.Text.RegularExpressions;
using Updaemon.Common.Utilities;

namespace Updaemon.GithubDistributionService.Models
{
    /// <summary>
    /// What an app's GitHub remote names: a repository, optionally the tag prefix its releases carry
    /// (for a repository that releases several apps), and optionally the asset to take from a release.
    /// Written <c>owner/repo[@prefix][/pattern]</c>. Only <see cref="Parse"/> makes one, so a remote in any
    /// other form is refused before anything is sent.
    /// </summary>
    /// <remarks>
    /// A prefix ends at the first <c>/</c>, so tags such as <c>cli/v1.2.3</c> cannot be named: the pattern
    /// follows that <c>/</c>. A remote written so, <c>owner/repo@cli/v</c>, reads as the
    /// prefix <c>cli</c>, which no such tag carries (the version must follow the prefix), so it fails naming
    /// the prefix rather than installing anything.
    /// </remarks>
    public sealed class GithubRemote
    {
        private const string Forms = "expected owner/repo or owner/repo@<tag prefix>, either optionally followed by /<pattern>";

        /// <summary>
        /// What must follow a prefix for a tag to carry it: the version, with or without a <c>v</c>, ending the
        /// tag or followed by a <c>-</c> or <c>+</c> suffix. Only the version is read, so digits in a suffix never
        /// join it, nor those of another app's tag (<c>cli2-v1.0.0</c> under <c>@cli</c> would otherwise be 2.1.0.0).
        /// A prefix that stops short of its separator can still take another app's tag whose name goes on with a
        /// version (<c>cli2.1-…</c> reads as 2.1), which is why the docs have a prefix run up to the version
        /// (<c>@cli-v</c>); no rule on the tag alone can tell that apart.
        /// </summary>
        /// <remarks>
        /// This rule stays here rather than in <see cref="IVersionParser"/>: a tag without a prefix is still read
        /// whole, every run of digits joined, as every plugin and self-update read versions, and changing that
        /// is outside telling a prefix's tags apart.
        /// </remarks>
        private static readonly Regex LeadingVersion = new Regex(@"^v?\d+(?:[._]\d+)*(?=$|[-+])", RegexOptions.CultureInvariant);

        private GithubRemote(string owner, string repo, string? tagPrefix, string? assetPattern)
        {
            Owner = owner;
            Repo = repo;
            TagPrefix = tagPrefix;
            AssetPattern = assetPattern;
        }

        public string Owner { get; }

        public string Repo { get; }

        /// <summary>What the tag of each release to consider starts with, up to its version; null to take the repository's latest release.</summary>
        public string? TagPrefix { get; }

        /// <summary>The asset to take; null for the build for this machine.</summary>
        public string? AssetPattern { get; }

        /// <summary>The repository as <c>owner/repo</c>.</summary>
        public string Repository => $"{Owner}/{Repo}";

        /// <summary>Reads a remote; leading and trailing slashes are ignored.</summary>
        /// <exception cref="ArgumentException">It is not of the form <c>owner/repo[@prefix][/pattern]</c>, or names an empty part.</exception>
        public static GithubRemote Parse(string remote)
        {
            string[] parts = remote.Trim('/').Split('/');
            if (parts.Length is < 2 or > 3)
            {
                throw Invalid(remote, Forms);
            }

            string owner = parts[0];
            string repo = parts[1];
            string? tagPrefix = null;
            int at = repo.IndexOf('@');
            if (at >= 0)
            {
                tagPrefix = repo[(at + 1)..];
                repo = repo[..at];
                if (tagPrefix.Length == 0)
                {
                    throw Invalid(remote, "the tag prefix after @ is empty");
                }
            }

            string? assetPattern = parts.Length == 3 ? parts[2] : null;
            if (owner.Length == 0 || repo.Length == 0 || assetPattern?.Length == 0)
            {
                throw Invalid(remote, Forms);
            }

            return new GithubRemote(owner, repo, tagPrefix, assetPattern);
        }

        /// <summary>
        /// The version a release tagged <paramref name="tag"/> is of. With a prefix, the tag carries it only when
        /// the version follows it directly, so <c>@cli</c> does not take <c>client-v9.0.0</c>; the prefix is removed
        /// before the version is read, so digits in it are not read as part of the version. Null when the tag
        /// does not carry the prefix or names no version.
        /// </summary>
        public Version? VersionOf(string tag, IVersionParser versionParser)
        {
            if (TagPrefix == null)
            {
                return versionParser.Parse(tag);
            }

            if (!tag.StartsWith(TagPrefix, StringComparison.Ordinal))
            {
                return null;
            }

            Match version = LeadingVersion.Match(tag[TagPrefix.Length..]);
            return version.Success ? versionParser.Parse(version.Value) : null;
        }

        /// <summary>The remote without its pattern, which <c>&lt;remote&gt;/&lt;pattern&gt;</c> extends to pick an asset.</summary>
        public override string ToString() => TagPrefix == null ? Repository : $"{Repository}@{TagPrefix}";

        private static ArgumentException Invalid(string remote, string problem) =>
            new ArgumentException($"Invalid GitHub remote '{remote}': {problem}.");
    }
}
