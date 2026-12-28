using FH6Manager.Core.Save;

namespace FH6Manager.Core.Backup;

/// <summary>一个可获得/可备份的存档配置（本机可能有多个 Xbox 账号）。</summary>
public sealed record SaveProfile
{
    public required string Key { get; init; }
    public required string AccountId { get; init; }
    public required string DisplayName { get; init; }
    public required SaveLocation Location { get; init; }
    public required int ContainerCount { get; init; }
    public required long TotalBytes { get; init; }
    public DateTimeOffset LastModified { get; init; }
    public bool GameRunning { get; init; }

    public string SizeText => TotalBytes >= 1024L * 1024 * 1024
        ? $"{TotalBytes / 1024.0 / 1024 / 1024:0.0} GB"
        : $"{TotalBytes / 1024.0 / 1024:0.0} MB";
}

public static class SaveProfiles
{
    public static IReadOnlyList<SaveProfile> DiscoverAll()
    {
        var result = new List<SaveProfile>();
        foreach (var location in SaveLocator.DiscoverAll())
        {
            var pgsName = Path.GetFileName(location.PgsUserRoot.TrimEnd(Path.DirectorySeparatorChar));
            var account = pgsName.StartsWith("u_", StringComparison.OrdinalIgnoreCase)
                ? pgsName.Split('_')[1]
                : pgsName;

            var (count, bytes, modified) = Measure(location.ContainersRoot);

            result.Add(new SaveProfile
            {
                Key = pgsName,
                AccountId = account,
                DisplayName = $"账号 {Mask(account)} · 存档 v{location.VersionFolder} · {Format(bytes)}",
                Location = location,
                ContainerCount = count,
                TotalBytes = bytes,
                LastModified = modified,
                GameRunning = location.GameRunning,
            });
        }

        return result.OrderByDescending(p => p.LastModified).ToList();
    }

    internal static (int Count, long Bytes, DateTimeOffset Modified) Measure(string root)
    {
        var count = 0;
        long bytes = 0;
        var modified = DateTimeOffset.MinValue;

        var dirOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var fileOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MaxRecursionDepth = 4,
        };

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(root, "*", dirOptions))
            {
                count++;
                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*", fileOptions))
                    {
                        try
                        {
                            var info = new FileInfo(file);
                            bytes += info.Length;
                            if (info.LastWriteTimeUtc > modified.UtcDateTime)
                                modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                        }
                        catch (Exception)
                        {
                            // 单文件不可访问忽略
                        }
                    }
                }
                catch (Exception)
                {
                    // 单个坏目录不影响其余容器统计
                }
            }
        }
        catch (Exception)
        {
            // 统计失败不影响列出
        }

        return (count, bytes, modified);
    }

    private static string Mask(string account) =>
        account.Length <= 7 ? account : account[..4] + "…" + account[^3..];

    private static string Format(long bytes) => $"{bytes / 1024.0 / 1024:0.0} MB";
}
