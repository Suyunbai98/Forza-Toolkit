using System.Diagnostics;
using System.Security.Cryptography;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Scan;

public sealed record ScanSummary(
    SaveLocation Location,
    int ContainerCount,
    long TotalBytes,
    string Fingerprint,
    double ElapsedMs,
    IReadOnlyDictionary<string, int> KindCounts,
    IReadOnlyList<SaveContainer> Containers);

public static class SaveScanner
{
    private static readonly string[] PayloadPreference =
    [
        "C_livery", "Data", "C_ProfileData", "EstateData", "C_ProfileBackup", "VersionFlags",
    ];

    public static ScanSummary Scan(SaveLocation location, bool hash = true)
    {
        var sw = Stopwatch.StartNew();
        var containers = new List<SaveContainer>();

        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot))
        {
            try
            {
                containers.Add(ReadContainer(dir, hash));
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[warn] {Path.GetFileName(dir)}: {ex.Message}");
            }
        }

        sw.Stop();
        var fingerprint = SaveFingerprint.Compute(location.SaveVersion, containers);
        var kindCounts = containers
            .GroupBy(c => c.Kind)
            .OrderByDescending(g => g.Count())
            .ToDictionary(g => g.Key.ToString(), g => g.Count());

        return new ScanSummary(location, containers.Count, containers.Sum(c => c.TotalBytes),
            fingerprint, Math.Round(sw.Elapsed.TotalMilliseconds, 2), kindCounts, containers);
    }

    public static SaveContainer ReadContainer(string dir, bool hash = true)
    {
        var name = Path.GetFileName(dir);
        var parsed = ContainerName.Parse(name);

        var files = new List<ContainerFile>();
        long total = 0;
        var modified = DateTimeOffset.MinValue;

        foreach (var file in Directory.EnumerateFiles(dir))
        {
            try
            {
                var info = new FileInfo(file);
                files.Add(new ContainerFile(info.Name, info.Length, new DateTimeOffset(info.LastWriteTime)));
                total += info.Length;
                if (info.LastWriteTimeUtc > modified.UtcDateTime) modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
            }
            catch (Exception)
            {
                // 单文件状态异常不中断容器扫描
            }
        }

        var payload = PickPayload(files);
        var thumb = files.FirstOrDefault(f => f.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                               f.Name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));

        SaveHeader? header = null;
        var headerFile = files.FirstOrDefault(f => f.Name.Equals("header", StringComparison.OrdinalIgnoreCase));
        if (headerFile is not null && headerFile.Bytes <= 1L * 1024 * 1024)
        {
            try
            {
                var bytes = File.ReadAllBytes(Path.Combine(dir, headerFile.Name));
                header = SaveHeader.Parse(bytes);
            }
            catch (Exception)
            {
                // header 读取异常不影响扫描
            }
        }

        string? sha = null;
        if (hash && payload is not null)
            sha = HashFile(Path.Combine(dir, payload.Name));

        return new SaveContainer
        {
            Name = name,
            DirectoryPath = dir,
            Parsed = parsed,
            Header = header,
            Files = files,
            PayloadFileName = payload?.Name,
            PayloadBytes = payload?.Bytes ?? 0,
            PayloadSha256 = sha,
            ThumbnailFileName = thumb?.Name,
            TotalBytes = total,
            ModifiedAt = modified,
        };
    }

    private static ContainerFile? PickPayload(List<ContainerFile> files)
    {
        foreach (var preferred in PayloadPreference)
        {
            var hit = files.FirstOrDefault(f => f.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }

        return files
            .Where(f => !f.Name.Equals("header", StringComparison.OrdinalIgnoreCase))
            .Where(f => !f.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                        !f.Name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.Bytes)
            .FirstOrDefault();
    }

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }
}
