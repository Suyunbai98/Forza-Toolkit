namespace FH6Manager.Core.Tuning;

/// <summary>
/// 一个玩家调校（目录名 Tuning_四位数车号_时间戳）。
/// 车号以 Data 文件内的编号为准；目录名编号只作对照。
/// </summary>
public sealed record TuningItem
{
    public required string ContainerName { get; init; }
    public required string DirectoryPath { get; init; }

    public required int ContainerCarId { get; init; }
    public required int CarId { get; init; }
    public bool CarIdMismatch => CarId != ContainerCarId;

    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Author { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>下载/保存到本地的时间（容器目录名里的时间戳）。</summary>
    public DateTimeOffset? DownloadedAt { get; init; }

    public DateTimeOffset ModifiedAt { get; init; }

    public int DataVersion { get; init; }
    public int DataVariant { get; init; }
    public int PayloadBytes { get; init; }
    public int NegativeSlots { get; init; }
    public int NumericValues { get; init; }

    public string? ThumbnailPath { get; init; }
    public string? CarName { get; init; }
    public string? CarModel { get; init; }

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? ContainerName : Title!;
    public string CarLabel => CarName ?? $"Car #{CarId}";
    public DateTimeOffset SortTime => CreatedAt ?? ModifiedAt;

    public string SearchText =>
        $"{DisplayTitle} {Author} {CarName} {CarModel} {ContainerName} {CarId}".ToLowerInvariant();
}
