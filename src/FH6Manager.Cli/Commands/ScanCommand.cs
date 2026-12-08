using System.Text;
using System.Text.Json;
using FH6Manager.Core.Scan;

namespace FH6Manager.Cli.Commands;

internal static class ScanCommand
{
    public static int Run(string[] args)
    {
        var location = CliSupport.ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var hash = !args.Contains("--no-hash");
        var summary = SaveScanner.Scan(location, hash);

        if (args.Contains("--json"))
        {
            var json = JsonSerializer.Serialize(ToPayload(summary), CliSupport.JsonOptions);
            var outIndex = Array.IndexOf(args, "--out");
            if (outIndex >= 0 && outIndex + 1 < args.Length)
            {
                var outPath = Path.GetFullPath(args[outIndex + 1]);
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                File.WriteAllText(outPath, json, new UTF8Encoding(false));
                Console.WriteLine($"JSON 已写入 {outPath}");
            }
            else
            {
                Console.WriteLine(json);
            }

            return 0;
        }

        Console.WriteLine($"存档目录 : {summary.Location.ContainersRoot}");
        Console.WriteLine($"版本目录 : {summary.Location.VersionFolder}   SaveVersion: {summary.Location.SaveVersion}");
        Console.WriteLine($"容器数量 : {summary.ContainerCount}   总字节: {CliSupport.FormatBytes(summary.TotalBytes)}   耗时: {summary.ElapsedMs} ms");
        Console.WriteLine($"指纹     : {summary.Fingerprint}");
        Console.WriteLine();

        foreach (var group in summary.Containers.GroupBy(c => c.Kind).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {group.Key,-16} {group.Count(),4}");

        Console.WriteLine();
        Console.WriteLine($"{"类型",-16}{"车号",6}  {"名称",-32}{"作者",-14}{"载荷",10}  {"载荷哈希",16}");
        foreach (var c in summary.Containers.OrderBy(c => c.Kind).ThenBy(c => c.Parsed.CarOrdinal).ThenBy(c => c.Name))
        {
            var name = c.Header?.DisplayName ?? c.Parsed.Slot ?? c.Name;
            var author = c.Header?.Author ?? "-";
            var hashShort = c.PayloadSha256 is null ? "-" : c.PayloadSha256[..12];
            Console.WriteLine($"{c.Kind,-16}{c.Parsed.CarOrdinal?.ToString() ?? "-",6}  {CliSupport.Trunc(name, 32),-32}{CliSupport.Trunc(author, 14),-14}{CliSupport.FormatBytes(c.PayloadBytes),10}  {hashShort,16}");
        }

        var parsed = summary.Containers.Count(c => c.Header?.IsParsed == true);
        var withHeader = summary.Containers.Count(c => c.Header is not null);
        Console.WriteLine();
        Console.WriteLine($"header 解析: {parsed}/{withHeader}");

        return 0;
    }

    private static object ToPayload(ScanSummary summary) => new
    {
        containersRoot = summary.Location.ContainersRoot,
        versionFolder = summary.Location.VersionFolder,
        saveVersion = summary.Location.SaveVersion,
        aumid = summary.Location.Aumid,
        syncStatus = summary.Location.SyncStatus,
        gameRunning = summary.Location.GameRunning,
        fingerprint = summary.Fingerprint,
        elapsedMs = summary.ElapsedMs,
        totalBytes = summary.TotalBytes,
        kindCounts = summary.KindCounts,
        containers = summary.Containers.Select(c => new
        {
            name = c.Name,
            kind = c.Kind.ToString(),
            type = c.Parsed.Type,
            carOrdinal = c.Parsed.CarOrdinal,
            slot = c.Parsed.Slot,
            createdAt = c.Parsed.CreatedAt?.ToString("O"),
            displayName = c.Header?.DisplayName,
            description = c.Header?.Description,
            author = c.Header?.Author,
            headerDate = c.Header?.CreatedAt?.ToString("O"),
            headerParsed = c.Header?.IsParsed ?? false,
            payloadFile = c.PayloadFileName,
            payloadBytes = c.PayloadBytes,
            payloadSha256 = c.PayloadSha256,
            thumbnail = c.ThumbnailFileName,
            totalBytes = c.TotalBytes,
            files = c.Files.Select(f => new { name = f.Name, bytes = f.Bytes }),
        }),
    };
}
