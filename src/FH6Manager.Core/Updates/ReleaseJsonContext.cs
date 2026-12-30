using System.Text.Json.Serialization;

namespace FH6Manager.Core.Updates;

internal sealed class ReleaseAssetDto
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

internal sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("prerelease")]
    public bool PreRelease { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("assets")]
    public List<ReleaseAssetDto>? Assets { get; set; }
}

internal sealed class GiteeReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("prerelease")]
    public bool PreRelease { get; set; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt { get; set; }

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("assets")]
    public List<ReleaseAssetDto>? Assets { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true)]
[JsonSerializable(typeof(GitHubReleaseDto))]
[JsonSerializable(typeof(GiteeReleaseDto))]
[JsonSerializable(typeof(ReleaseAssetDto))]
[JsonSerializable(typeof(UpdateCacheState))]
internal sealed partial class ReleaseJsonContext : JsonSerializerContext
{
}

internal static class ReleaseAssetSelector
{
    public const string ChecksumsFileName = "SHA256SUMS.txt";

    public static (ReleaseAsset? Package, ReleaseAsset? Checksums) Select(IEnumerable<ReleaseAssetDto>? dtos)
    {
        if (dtos is null) return (null, null);

        ReleaseAsset? preferredPackage = null;
        ReleaseAsset? legacyPackage = null;
        ReleaseAsset? checksums = null;

        foreach (var dto in dtos)
        {
            var name = dto.Name?.Trim();
            var url = dto.BrowserDownloadUrl?.Trim();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;

            if (string.Equals(name, ChecksumsFileName, StringComparison.OrdinalIgnoreCase))
            {
                checksums ??= new ReleaseAsset(name, url, dto.Size);
                continue;
            }

            if (IsSourceArchive(name, url)) continue;

            if (name.StartsWith("Forza-Toolkit-", StringComparison.OrdinalIgnoreCase) &&
                name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                preferredPackage ??= new ReleaseAsset(name, url, dto.Size);
            }
            else if (name.StartsWith("FH6工具箱-", StringComparison.OrdinalIgnoreCase) &&
                     name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase))
            {
                legacyPackage ??= new ReleaseAsset(name, url, dto.Size);
            }
        }

        return (preferredPackage ?? legacyPackage, checksums);
    }

    private static bool IsSourceArchive(string name, string url)
    {
        if (name.Contains("source", StringComparison.OrdinalIgnoreCase)) return true;
        if (url.Contains("/repository/archive/", StringComparison.OrdinalIgnoreCase)) return true;
        if (url.Contains("/archive/refs/", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
