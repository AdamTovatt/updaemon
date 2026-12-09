using System.Text.Json.Serialization;

namespace Updaemon.GithubDistributionService.Models
{
    /// <summary>
    /// Represents a GitHub release.
    /// </summary>
    public class GithubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("assets")]
        public GithubAsset[] Assets { get; set; } = Array.Empty<GithubAsset>();
    }
}

