using FH6Manager.Core.Updates;

namespace FH6Manager.Cli.Commands;

internal static class CheckUpdateCommand
{
    public static int Run(string[] args)
    {
        var force = args.Contains("--force", StringComparer.OrdinalIgnoreCase);
        var current = AppVersion.GetCurrentVersion(typeof(CheckUpdateCommand).Assembly);
        var service = new UpdateCheckService();

        var result = service.CheckAsync(current, new UpdateCheckOptions(Force: force)).GetAwaiter().GetResult();

        Console.WriteLine($"当前版本: {current.ToDisplayString()}");
        Console.WriteLine($"检查状态: {result.Status}");
        Console.WriteLine($"命中来源: {(result.HitSource?.ToString() ?? "-")}{(result.FromCache ? "（缓存）" : string.Empty)}");

        if (result.Release is { } release)
        {
            Console.WriteLine($"最新版本: {release.Version.ToDisplayString()}（{release.TagName}）");
            Console.WriteLine($"发布页面: {release.HtmlUrl}");
            Console.WriteLine($"更新资产: {(release.PackageAsset?.Name ?? "未找到")}");
            Console.WriteLine($"校验清单: {(release.ChecksumsAsset?.Name ?? "未找到")}");
        }

        if (!string.IsNullOrWhiteSpace(result.Error))
            Console.Error.WriteLine($"详情: {result.Error}");

        return result.Status switch
        {
            UpdateCheckStatus.UpdateAvailable => 0,
            UpdateCheckStatus.UpToDate => 0,
            UpdateCheckStatus.RateLimited => 3,
            _ => 1,
        };
    }
}
