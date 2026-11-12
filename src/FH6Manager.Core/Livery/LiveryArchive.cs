using System.IO.Compression;
using System.Text.RegularExpressions;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Livery;

public sealed record LiveryPackageFile(string RelativePath, long Bytes);

/// <summary>
/// 一个涂装压缩包（或包内一个涂装目录）的只读预览信息。
/// 压缩包只允许包含一个 Livery_四位数_时间戳 目录及其文件，不包含说明/清单等其它内容。
/// </summary>
public sealed record LiveryPackage(
    string ZipPath,
    string FolderName,
    string? Title,
    string? Author,
    string? Description,
    int CarId,
    int ContainerCarId,
    DateTimeOffset? CreatedAt,
    long PayloadBytes,
    string? ThumbnailName,
    byte[]? ThumbnailBytes,
    IReadOnlyList<LiveryPackageFile> Files)
{
    public bool CarIdMismatch => CarId != ContainerCarId;
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? FolderName : Title!;
}

public sealed record LiveryReadResult(IReadOnlyList<LiveryPackage> Packages, IReadOnlyList<string> Errors)
{
    public bool HasAny => Packages.Count > 0;
}

public sealed record LiveryImportResult(string FolderName, string DirectoryPath, int FilesWritten, long Bytes);

/// <summary>
/// 涂装压缩包的读取、导入、导出。
/// 压缩包结构：&lt;Livery_四位数_时间戳&gt;/C_livery, header, bigThumb.webp …
/// </summary>
public static partial class LiveryArchive
{
    public const string PayloadName = "C_livery";
    public const string HeaderName = "header";

    [GeneratedRegex(@"^Livery_(\d{4})_(\d{14})$", RegexOptions.CultureInvariant)]
    private static partial Regex FolderPattern();

    /// <summary>只读取、不写入。返回能识别出的涂装与错误清单。</summary>
    public static LiveryReadResult Read(string zipPath, CarCatalog? catalog = null)
    {
        catalog ??= CarCatalog.LoadDefault();
        var packages = new List<LiveryPackage>();
        var errors = new List<string>();

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var groups = zip.Entries
                .Where(e => !string.IsNullOrEmpty(e.Name))
                .GroupBy(e => e.FullName.Split('/')[0], StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (groups.Count == 0)
                errors.Add($"{Path.GetFileName(zipPath)}: 压缩包为空");

            foreach (var group in groups)
            {
                try
                {
                    packages.Add(ReadGroup(zipPath, group.Key, group.ToList()));
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(zipPath)}/{group.Key}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"{Path.GetFileName(zipPath)}: 无法打开压缩包（{ex.Message}）");
        }

        return new LiveryReadResult(packages, errors);
    }

    private static LiveryPackage ReadGroup(string zipPath, string folder, List<ZipArchiveEntry> entries)
    {
        if (!FolderPattern().IsMatch(folder))
            throw new FormatException("目录名不符合 Livery_四位数编号_时间戳");

        var files = entries
            .Select(e => new LiveryPackageFile(e.FullName[(folder.Length + 1)..], e.Length))
            .ToList();

        var payloadEntry = entries.FirstOrDefault(e => Rel(e, folder).Equals(PayloadName, StringComparison.OrdinalIgnoreCase))
                           ?? throw new FormatException("缺少 C_livery");

        if (!entries.Any(e => Rel(e, folder).Equals(HeaderName, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("缺少 header");

        var payloadBytes = ReadAll(payloadEntry);
        if (!LiveryCodec.TryDecodeEnvelope(payloadBytes, out var envelope, out var decodeError) || envelope is null)
            throw new FormatException("C_livery 解包失败：" + decodeError);

        var doc = LiveryCodec.Parse(envelope.Payload);
        var carId = doc.Header.CarOrdinal
                    ?? throw new FormatException("涂装文件内没有车号");

        var headerEntry = entries.First(e => Rel(e, folder).Equals(HeaderName, StringComparison.OrdinalIgnoreCase));
        var header = SaveHeader.Parse(ReadAll(headerEntry));

        var thumbEntry = entries
            .Where(e => Rel(e, folder).EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                        Rel(e, folder).EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => Rel(e, folder).Contains("bigThumb", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

        byte[]? thumb = thumbEntry is null ? null : ReadAll(thumbEntry);

        LiveryLibrary.TryParseName(folder, out var containerCarId, out _);

        return new LiveryPackage(
            zipPath, folder,
            header.DisplayName, header.Author, header.Description,
            carId, containerCarId, header.CreatedAt,
            envelope.UncompressedLength,
            thumbEntry?.Name,
            thumb,
            files);
    }

    /// <summary>导入到存档目录（先解压到临时目录，校验通过后原子替换）。</summary>
    public static LiveryImportResult Import(LiveryPackage package, SaveLocation location, bool overwrite = true)
    {
        if (!FolderPattern().IsMatch(package.FolderName))
            throw new FormatException("涂装目录名不符合 Livery_四位数编号_时间戳");

        var root = Path.GetFullPath(location.ContainersRoot);
        var target = Path.GetFullPath(Path.Combine(root, package.FolderName));
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("目标路径越界");

        var existed = Directory.Exists(target);
        if (existed && !overwrite) throw new InvalidOperationException("目标涂装已存在");

        var temp = target + ".import-" + Guid.NewGuid().ToString("N")[..6];

        try
        {
            Directory.CreateDirectory(temp);
            long bytes = 0;
            var count = 0;

            using (var zip = ZipFile.OpenRead(package.ZipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var name = entry.FullName;
                    if (!name.StartsWith(package.FolderName + "/", StringComparison.OrdinalIgnoreCase)) continue;

                    var relative = name[(package.FolderName.Length + 1)..];
                    var destination = Path.Combine(temp, relative);
                    if (!Path.GetFullPath(destination).StartsWith(temp, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("压缩包包含越界路径");

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    entry.ExtractToFile(destination, overwrite: true);
                    bytes += new FileInfo(destination).Length;
                    count++;
                }
            }

            // 写后校验：C_livery 必须能解析且车号一致
            var payloadPath = Path.Combine(temp, PayloadName);
            if (!File.Exists(payloadPath)) throw new InvalidDataException("压缩包缺少 C_livery");
            if (!LiveryCodec.TryDecodeEnvelope(File.ReadAllBytes(payloadPath), out var envelope, out var decodeError))
                throw new InvalidDataException("C_livery 校验失败：" + decodeError);
            var doc = LiveryCodec.Parse(envelope!.Payload);
            if (doc.Header.CarOrdinal != package.CarId)
                throw new InvalidDataException("导入后车号与预览不一致");

            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(temp, target);

            return new LiveryImportResult(package.FolderName, target, count, bytes);
        }
        catch
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); } catch { }
            throw;
        }
    }

    /// <summary>导出为压缩包：只含一个 Livery 目录及其文件。</summary>
    public static string Export(LiveryItem item, string destinationZip)
    {
        var full = Path.GetFullPath(destinationZip);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        using (var zip = ZipFile.Open(full, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(item.DirectoryPath, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(item.DirectoryPath, file).Replace('\\', '/');
                var entry = zip.CreateEntry($"{item.ContainerName}/{relative}", CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                using var fileStream = File.OpenRead(file);
                fileStream.CopyTo(entryStream);
            }
        }

        return full;
    }

    public static IReadOnlyList<string> ExportMany(IEnumerable<LiveryItem> items, string directory)
    {
        Directory.CreateDirectory(directory);
        var written = new List<string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var name = SuggestFileName(item);
            var target = Path.Combine(directory, name);
            var n = 1;
            while (!used.Add(target) || File.Exists(target))
                target = Path.Combine(directory, Path.GetFileNameWithoutExtension(name) + "_" + n++ + ".zip");

            written.Add(Export(item, target));
        }

        return written;
    }

    public static string SuggestFileName(LiveryItem item)
    {
        var car = Safe(item.CarName ?? $"car{item.CarId}");
        var title = Safe(item.DisplayTitle);
        return $"{car}__{title}.zip";
    }

    private static string Safe(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray();
        var result = new string(chars).Trim();
        return result.Length switch
        {
            0 => "livery",
            > 60 => result[..60],
            _ => result,
        };
    }

    private static string Rel(ZipArchiveEntry entry, string folder) =>
        entry.FullName[(folder.Length + 1)..];

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
