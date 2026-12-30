namespace FH6Manager.Core.Updates;

public enum ReleaseSource
{
    GitHub,
    Gitee,
}

public sealed record ReleaseAsset(string Name, string DownloadUrl, long Size);

public sealed record ReleaseInfo(
    string TagName,
    AppVersion Version,
    string Name,
    string Body,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    bool IsPreRelease,
    ReleaseSource Source,
    ReleaseAsset? PackageAsset,
    ReleaseAsset? ChecksumsAsset);

public enum UpdateCheckStatus
{
    UpdateAvailable,
    UpToDate,
    RateLimited,
    Failed,
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    AppVersion CurrentVersion,
    ReleaseInfo? Release,
    ReleaseSource? HitSource,
    bool FromCache,
    bool WasSkipped,
    string? Error,
    DateTimeOffset CheckedAtUtc);

public sealed record UpdateCheckOptions(
    bool Force = false,
    string? SkippedVersion = null,
    TimeSpan? Cooldown = null);

public enum ProviderFetchStatus
{
    Ok,
    NotModified,
    RateLimited,
    Unavailable,
}

public sealed record ProviderFetchOutcome(
    ProviderFetchStatus Status,
    ReleaseSource Source,
    ReleaseInfo? Release = null,
    string? ETag = null,
    string? Error = null);

public sealed class UpdateCacheState
{
    public DateTimeOffset? LastCheckUtc { get; set; }
    public ReleaseSource? LastHitSource { get; set; }
    public string? GitHubETag { get; set; }
    public CachedReleaseSnapshot? GitHubCachedRelease { get; set; }
    public string? GiteeETag { get; set; }
    public CachedReleaseSnapshot? GiteeCachedRelease { get; set; }
}

public sealed class CachedReleaseSnapshot
{
    public string TagName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public string HtmlUrl { get; set; } = string.Empty;
    public DateTimeOffset? PublishedAt { get; set; }
    public bool IsPreRelease { get; set; }
    public ReleaseSource Source { get; set; }
    public CachedAssetSnapshot? PackageAsset { get; set; }
    public CachedAssetSnapshot? ChecksumsAsset { get; set; }

    public static CachedReleaseSnapshot FromRelease(ReleaseInfo info) => new()
    {
        TagName = info.TagName,
        Name = info.Name,
        Body = info.Body,
        HtmlUrl = info.HtmlUrl,
        PublishedAt = info.PublishedAt,
        IsPreRelease = info.IsPreRelease,
        Source = info.Source,
        PackageAsset = info.PackageAsset is null ? null : CachedAssetSnapshot.FromAsset(info.PackageAsset),
        ChecksumsAsset = info.ChecksumsAsset is null ? null : CachedAssetSnapshot.FromAsset(info.ChecksumsAsset),
    };

    public ReleaseInfo? ToRelease()
    {
        if (!AppVersion.TryParse(TagName, out var version)) return null;
        return new ReleaseInfo(
            TagName,
            version,
            Name,
            Body,
            HtmlUrl,
            PublishedAt,
            IsPreRelease,
            Source,
            PackageAsset?.ToAsset(),
            ChecksumsAsset?.ToAsset());
    }
}

public sealed class CachedAssetSnapshot
{
    public string Name { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public long Size { get; set; }

    public static CachedAssetSnapshot FromAsset(ReleaseAsset asset) => new()
    {
        Name = asset.Name,
        DownloadUrl = asset.DownloadUrl,
        Size = asset.Size,
    };

    public ReleaseAsset ToAsset() => new(Name, DownloadUrl, Size);
}

public enum UpdateDownloadStatus
{
    Ready,
    ManualDownloadRequired,
    VerificationFailed,
    AccessDenied,
    Cancelled,
    Failed,
}

public sealed record UpdateDownloadProgress(
    long BytesDownloaded,
    long? TotalBytes,
    double BytesPerSecond,
    ReleaseSource Source,
    string Stage);

public sealed record UpdateDownloadResult(
    UpdateDownloadStatus Status,
    string? StagedDirectory,
    string? EffectiveRootDirectory,
    string? ExpectedSha256,
    string? ActualSha256,
    ReleaseSource? Source,
    string? ManualDownloadUrl,
    string? Error);

public sealed record UpdateHandoffPlan(
    string UpdaterExecutablePath,
    IReadOnlyList<string> ArgumentList,
    string SourceDirectory,
    string TargetDirectory,
    string BackupDirectory,
    string LaunchRelativePath,
    string NewVersion);
