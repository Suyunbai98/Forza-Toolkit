namespace FH6Manager.Core.Livery;

/// <summary>
/// 一个玩家涂装（目录名严格匹配 <c>Livery_数字_时间戳</c>）。
/// 车号一律以 <c>C_livery</c> 内的 vlrc 头为准：容器目录名可能与之不一致。
/// </summary>
public sealed record LiveryItem
{
    public required string ContainerName { get; init; }
    public required string DirectoryPath { get; init; }

    /// <summary>目录名里的车号（仅用于对照）。</summary>
    public required int ContainerCarId { get; init; }

    /// <summary>文件内 vlrc 头的车号（权威值）。</summary>
    public required int CarId { get; init; }

    public bool CarIdMismatch => CarId != ContainerCarId;

    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Author { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>下载/保存到本地的时间（容器目录名里的时间戳）。</summary>
    public DateTimeOffset? DownloadedAt { get; init; }

    public DateTimeOffset ModifiedAt { get; init; }

    /// <summary>涂装层数（从 C_livery 的 yrvl 统计表求和）。</summary>
    public int? LayerCount { get; init; }

    public int PayloadVersion { get; init; }
    public int SectionCount { get; init; }
    public long PayloadBytes { get; init; }

    public string? ThumbnailPath { get; init; }
    public string? ThumbnailFileName { get; init; }

    /// <summary>header 中提取的全部候选 26 位涂装 Token（分享 GUID #1 与本地内容 GUID #2）。</summary>
    public IReadOnlyList<string> LiveryTokens { get; init; } = [];

    /// <summary>主涂装 Token（兼容旧访问方；无候选时为 null）。</summary>
    public string? LiveryToken => LiveryTokens.Count > 0 ? LiveryTokens[0] : null;

    public string? CarName { get; init; }
    public string? CarModel { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? ContainerName : Title!;
    public string CarLabel => CarName ?? $"Car #{CarId}";
    public DateTimeOffset SortTime => CreatedAt ?? ModifiedAt;

    public string SearchText =>
        $"{DisplayTitle} {Author} {CarName} {CarModel} {ContainerName} {CarId}".ToLowerInvariant();
}
