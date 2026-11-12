namespace FH6Manager.Core.Save;

public sealed record ContainerFile(string Name, long Bytes, DateTimeOffset ModifiedAt);

/// <summary>存档中的一个容器目录（= 一件“东西”：一个涂装、一套调校、一份档案…）。</summary>
public sealed record SaveContainer
{
    public required string Name { get; init; }
    public required string DirectoryPath { get; init; }
    public required ContainerName Parsed { get; init; }
    public ContainerKind Kind => Parsed.Kind;

    public SaveHeader? Header { get; init; }
    public IReadOnlyList<ContainerFile> Files { get; init; } = [];
    public string? PayloadFileName { get; init; }
    public long PayloadBytes { get; init; }
    public string? PayloadSha256 { get; init; }
    public string? ThumbnailFileName { get; init; }
    public long TotalBytes { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }
}
