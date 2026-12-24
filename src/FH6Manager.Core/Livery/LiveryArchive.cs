using System.IO.Compression;
using System.Text.RegularExpressions;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.IO;
using FH6Manager.Core.Save;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Common.Tar;
using SharpCompress.Readers;

namespace FH6Manager.Core.Livery;

public sealed record LiveryPackageFile(string RelativePath, long Bytes);

/// <summary>
/// 一个涂装压缩包的只读预览信息。
/// 压缩包只允许包含一个 Livery_四位数_时间戳 目录及其文件。
/// </summary>
public sealed record LiveryPackage(
    string ArchivePath,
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

/// <summary>涂装归档解压/预览的字节上限：单文件 32 MB、累计 128 MB。</summary>
public sealed record LiveryArchiveLimits(long MaxEntryBytes = 32L * 1024 * 1024, long MaxTotalBytes = 128L * 1024 * 1024)
{
    public static LiveryArchiveLimits Default { get; } = new();
}

/// <summary>
/// 涂装压缩包的读取、导入、导出。
/// 读取支持 zip / 7z / rar / tar（SharpCompress），导出统一为 zip。
/// 结构：&lt;Livery_四位数_时间戳&gt;/C_livery, header, bigThumb.webp …
/// </summary>
public static partial class LiveryArchive
{
    public const string PayloadName = "C_livery";
    public const string HeaderName = "header";

    public static readonly string[] SupportedExtensions = [".zip", ".7z", ".rar", ".tar"];

    // 归档条目名里不允许出现的字符（按 Windows 规则，避免解压后出现异常文件名）。
    private static readonly char[] InvalidEntryNameChars = ['<', '>', ':', '"', '|', '?', '*'];

    private static readonly HashSet<string> ReservedEntryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    [GeneratedRegex(@"^Livery_(\d{4})_(\d{14})$", RegexOptions.CultureInvariant)]
    private static partial Regex FolderPattern();

    public static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>只读取、不写入；每个读入内存的条目与累计大小受上限约束。</summary>
    public static LiveryReadResult Read(
        string archivePath, LiveryArchiveLimits? limits = null)
    {
        limits ??= LiveryArchiveLimits.Default;
        long totalBytes = 0;
        var packages = new List<LiveryPackage>();
        var errors = new List<string>();
        var fileName = Path.GetFileName(archivePath);

        var filesByFolder = new Dictionary<string, List<LiveryPackageFile>>(StringComparer.OrdinalIgnoreCase);
        var blobs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        try
        {
            // ZIP 符号链接标记在中央目录 external attributes 里，SharpCompress 流式 Entry 不暴露；
            // 预览阶段先扫一遍，与 Import 保持同样的拒绝标准。
            RejectZipSymlinks(archivePath);

            WithEntries(archivePath, reader =>
            {
                while (reader.MoveToNextEntry())
                {
                    var entry = reader.Entry;
                    if (entry.IsDirectory) continue;

                    // 预览阶段就拦截符号链接/特殊条目与非法路径，不再等到点击导入才报错。
                    if (IsSpecialEntry(entry))
                        throw new InvalidDataException("压缩包包含符号链接或特殊条目：" + entry.Key);

                    var full = Normalize(entry.Key);
                    var slash = full.IndexOf('/');
                    if (slash <= 0) continue;

                    var folder = full[..slash];
                    var relative = full[(slash + 1)..];
                    if (relative.Length == 0) continue;

                    if (!TryGetEntryPath(entry.Key, folder, out var checkedRelative, out var pathError))
                    {
                        if (pathError is not null)
                            throw new InvalidDataException($"压缩包包含非法路径条目（{pathError}）：{entry.Key}");
                        continue;
                    }

                    relative = checkedRelative;

                    var shouldRead =
                        relative.Equals(PayloadName, StringComparison.OrdinalIgnoreCase) ||
                        relative.Equals(HeaderName, StringComparison.OrdinalIgnoreCase) ||
                        relative.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                        relative.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

                    // 用 data descriptor 的 ZIP，流的本地头里 Size 为 0；对会读入内存的条目
                    // 用实际读到的字节数修正，避免导入后“大小不一致”的误判。
                    var size = entry.Size;
                    if (shouldRead)
                    {
                        // 与 Import 对齐：按动态剩余配额限流，极端文件在读取初期即被阻断。
                        var remainingTotal = limits.MaxTotalBytes - totalBytes;
                        if (remainingTotal <= 0)
                            throw new InvalidDataException($"累计读取大小超过上限 {limits.MaxTotalBytes} 字节");

                        var data = BoundedStreamCopier.ReadAll(
                            reader.OpenEntryStream(), Math.Min(limits.MaxEntryBytes, remainingTotal), relative);
                        totalBytes += data.Length;

                        blobs[folder + "/" + relative] = data;
                        if (size == 0) size = data.Length;
                    }

                    if (!filesByFolder.TryGetValue(folder, out var list))
                        filesByFolder[folder] = list = [];
                    list.Add(new LiveryPackageFile(relative, size));
                }
            });
        }
        catch (Exception ex)
        {
            errors.Add($"{fileName}: 无法打开压缩包（{ex.Message}）");
            return new LiveryReadResult([], errors);
        }

        if (filesByFolder.Count == 0)
        {
            errors.Add($"{fileName}: 压缩包里没有文件");
            return new LiveryReadResult([], errors);
        }

        foreach (var (folder, files) in filesByFolder)
        {
            try
            {
                packages.Add(BuildPackage(archivePath, folder, files, blobs));
            }
            catch (Exception ex)
            {
                errors.Add($"{fileName}/{folder}: {ex.Message}");
            }
        }

        return new LiveryReadResult(packages, errors);
    }

    private static LiveryPackage BuildPackage(
        string archivePath, string folder, List<LiveryPackageFile> files, Dictionary<string, byte[]> blobs)
    {
        if (!FolderPattern().IsMatch(folder))
            throw new FormatException("目录名不符合 Livery_四位数编号_时间戳");

        if (!files.Any(f => f.RelativePath.Equals(PayloadName, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("缺少 C_livery");
        if (!files.Any(f => f.RelativePath.Equals(HeaderName, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("缺少 header");

        if (!blobs.TryGetValue(folder + "/" + PayloadName, out var payloadBytes))
            throw new FormatException("无法读取 C_livery");

        if (!LiveryCodec.TryDecodeEnvelope(payloadBytes, out var envelope, out var decodeError) || envelope is null)
            throw new FormatException("C_livery 解包失败：" + decodeError);

        var doc = LiveryCodec.Parse(envelope.Payload);
        var carId = doc.Header.CarOrdinal ?? throw new FormatException("涂装文件内没有车号");

        blobs.TryGetValue(folder + "/" + HeaderName, out var headerBytes);
        var header = headerBytes is null ? null : SaveHeader.Parse(headerBytes);

        var thumbRelative = files
            .Select(f => f.RelativePath)
            .Where(n => n.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => n.Contains("bigThumb", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

        byte[]? thumb = null;
        if (thumbRelative is not null)
            blobs.TryGetValue(folder + "/" + thumbRelative, out thumb);

        LiveryLibrary.TryParseName(folder, out var containerCarId, out _);

        return new LiveryPackage(
            archivePath, folder,
            header?.DisplayName, header?.Author, header?.Description,
            carId, containerCarId, header?.CreatedAt,
            envelope.UncompressedLength,
            thumbRelative,
            thumb,
            files);
    }

    internal const string ImportSuffix = ".import-";
    internal const string BackupSuffix = ".bak-";

    /// <summary>异常退出残留的临时目录/已过期备份，超过这个时间才由清理策略回收。</summary>
    private static readonly TimeSpan StaleArtifactAge = TimeSpan.FromHours(1);

    /// <summary>
    /// 导入到存档目录：先解压到临时目录并逐文件校验，再用可回滚的方式替换正式目录。
    /// 旧目录先改名为同级备份，新目录就位成功后才删除备份；新目录移动失败时把旧目录移回。
    /// 异常退出留下的临时目录 / 已过期备份由 <see cref="CleanupStaleArtifacts"/> 清理。
    /// </summary>
    public static LiveryImportResult Import(
        LiveryPackage package,
        SaveLocation location,
        bool overwrite = true,
        LiveryArchiveLimits? limits = null,
        bool allowWhileGameRunning = false,
        Func<bool>? gameRunningProbe = null)
    {
        limits ??= LiveryArchiveLimits.Default;

        // 与 BackupService.Restore 对齐：入口先实时复核游戏状态，防止批量导入中途启动游戏。
        if (!allowWhileGameRunning && (gameRunningProbe ?? SaveLocator.IsGameRunning)())
            throw new InvalidOperationException("游戏正在运行，请先退出游戏再导入涂装。");

        if (!FolderPattern().IsMatch(package.FolderName))
            throw new FormatException("涂装目录名不符合 Livery_四位数编号_时间戳");

        var root = Path.GetFullPath(location.ContainersRoot);

        // 复用统一的路径包含判断：正确处理 ContainersRoot 末尾自带分隔符（避免拼出双斜杠误拒）。
        var target = ResolveUnder(root, package.FolderName);

        if (File.Exists(target))
            throw new InvalidOperationException("目标位置已存在同名文件");

        var existed = Directory.Exists(target);
        if (existed && !overwrite) throw new InvalidOperationException("目标涂装已存在");

        // zip 的符号链接用 Unix mode 标记在 external attributes 里，先按 zip 中央目录扫一遍；
        // tar/7z/rar 的链接由提取循环里的 LinkTarget / Mode 检查兜底。
        RejectZipSymlinks(package.ArchivePath);

        // 清理上次异常退出留下的同目录临时目录；超过 1 小时才动，避免影响并发导入。
        CleanupStaleArtifacts(root);

        var temp = target + ImportSuffix + Guid.NewGuid().ToString("N")[..6];

        try
        {
            Directory.CreateDirectory(temp);
            long bytes = 0;
            long totalBytes = 0;
            var count = 0;

            WithEntries(package.ArchivePath, reader =>
            {
                while (reader.MoveToNextEntry())
                {
                    var entry = reader.Entry;
                    if (entry.IsDirectory) continue;

                    if (IsSpecialEntry(entry))
                        throw new InvalidDataException("压缩包包含符号链接或特殊条目：" + entry.Key);

                    if (!TryGetEntryPath(entry.Key, package.FolderName, out var relative, out var pathError))
                    {
                        if (pathError is not null)
                            throw new InvalidDataException($"压缩包包含非法路径条目（{pathError}）：{entry.Key}");
                        continue;
                    }

                    var destination = ResolveUnder(temp, relative);

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                    var remainingTotal = limits.MaxTotalBytes - totalBytes;
                    if (remainingTotal <= 0)
                        throw new InvalidDataException($"累计解压大小超过上限 {limits.MaxTotalBytes} 字节");

                    using (var input = reader.OpenEntryStream())
                    using (var output = File.Create(destination))
                    {
                        var written = BoundedStreamCopier.Copy(
                            input, output, Math.Min(limits.MaxEntryBytes, remainingTotal), relative);
                        totalBytes += written;
                        bytes += written;
                    }

                    count++;
                }
            });

            // 完整解压校验：清单里的每个文件都必须存在且大小一致，然后才允许碰正式目录。
            VerifyExtracted(temp, package.Files);

            var payloadPath = Path.Combine(temp, PayloadName);
            if (!File.Exists(payloadPath)) throw new InvalidDataException("压缩包缺少 C_livery");
            if (!LiveryCodec.TryDecodeEnvelope(File.ReadAllBytes(payloadPath), out var envelope, out var decodeError))
                throw new InvalidDataException("C_livery 校验失败：" + decodeError);
            var doc = LiveryCodec.Parse(envelope!.Payload);
            if (doc.Header.CarOrdinal != package.CarId)
                throw new InvalidDataException("导入后车号与预览不一致");

            // 写盘前再次复核：解压耗时期间用户可能已启动游戏。
            if (!allowWhileGameRunning && (gameRunningProbe ?? SaveLocator.IsGameRunning)())
                throw new InvalidOperationException("游戏正在运行，请先退出游戏再导入涂装。");

            ReplaceDirectory(temp, target, existed);

            return new LiveryImportResult(package.FolderName, target, count, bytes);
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
    }

    /// <summary>用临时目录替换正式目录；原目录先改名备份，失败则回滚，成功后才删备份。</summary>
    internal static void ReplaceDirectory(string tempDirectory, string targetDirectory, bool targetExists)
    {
        string? backup = null;

        if (targetExists)
        {
            backup = targetDirectory + BackupSuffix + Guid.NewGuid().ToString("N")[..6];
            Directory.Move(targetDirectory, backup);
        }

        try
        {
            Directory.Move(tempDirectory, targetDirectory);
        }
        catch (Exception moveError)
        {
            if (backup is null)
                throw new IOException("写入涂装目录失败：" + moveError.Message, moveError);

            try
            {
                if (!Directory.Exists(targetDirectory))
                    Directory.Move(backup, targetDirectory);
            }
            catch (Exception rollbackError)
            {
                throw new IOException(
                    $"写入涂装目录失败，旧目录未能自动移回；原目录保留在 {backup}。" +
                    $"原始错误：{moveError.Message}；回滚错误：{rollbackError.Message}", moveError);
            }

            throw new IOException("写入涂装目录失败，已恢复原目录：" + moveError.Message, moveError);
        }

        if (backup is not null)
            TryDeleteDirectory(backup);
    }

    /// <summary>
    /// 清理异常退出留下的导入残留：临时目录直接回收；备份目录仅在正式目录已存在时回收
    /// （正式目录缺失时备份可能是唯一副本，保留供人工恢复）。
    /// </summary>
    public static int CleanupStaleArtifacts(string containersRoot, TimeSpan? olderThan = null)
    {
        if (!Directory.Exists(containersRoot)) return 0;

        var age = olderThan ?? StaleArtifactAge;
        var cutoff = DateTime.UtcNow - age;
        var removed = 0;

        foreach (var dir in Directory.EnumerateDirectories(containersRoot))
        {
            var name = Path.GetFileName(dir);
            if (!TrySplitArtifactName(name, out var baseName, out var isBackup)) continue;
            if (!FolderPattern().IsMatch(baseName)) continue;

            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) > cutoff) continue;

                var target = Path.Combine(containersRoot, baseName);
                if (isBackup && !Directory.Exists(target)) continue;

                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch
            {
                // 单个目录删不掉不影响导入
            }
        }

        return removed;
    }

    private static void VerifyExtracted(string directory, IReadOnlyList<LiveryPackageFile> files)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var relative = file.RelativePath.Replace('\\', '/');
            if (relative.Length == 0 || !seen.Add(relative)) continue;

            var path = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                throw new InvalidDataException("解压不完整，缺少文件：" + relative);

            // Bytes 为 0 表示该条目大小未知（例如流式 ZIP 的 data descriptor），只能校验存在性。
            var actual = new FileInfo(path).Length;
            if (file.Bytes > 0 && actual != file.Bytes)
                throw new InvalidDataException($"解压文件大小不一致：{relative}（{actual} ≠ {file.Bytes}）");
        }
    }

    /// <summary>
    /// 把归档条目名解析为相对目标目录的路径。
    /// 不属于该目录的条目返回 false 且 error 为空；路径非法时返回 false 并给出原因。
    /// </summary>
    private static bool TryGetEntryPath(string? key, string folderName, out string relative, out string? error)
    {
        relative = string.Empty;
        error = null;
        if (string.IsNullOrEmpty(key)) return false;

        var normalized = key.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        if (normalized.Length == 0) return false;

        if (Path.IsPathRooted(key) || normalized.StartsWith('/') ||
            (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':'))
        {
            error = "绝对路径";
            return false;
        }

        var parts = normalized.Split('/');
        if (parts.Length < 2 || !string.Equals(parts[0], folderName, StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                error = "空路径段";
                return false;
            }

            if (part is "." or "..")
            {
                error = "包含 . 或 .. 路径段";
                return false;
            }

            if (part.Any(char.IsControl))
            {
                error = "包含控制字符";
                return false;
            }

            if (part.IndexOfAny(InvalidEntryNameChars) >= 0)
            {
                error = "包含非法字符";
                return false;
            }

            if (part[^1] is ' ' or '.')
            {
                error = "路径段以空格或点结尾";
                return false;
            }

            if (ReservedEntryNames.Contains(part.Split('.')[0]))
            {
                error = "使用了 Windows 保留名称";
                return false;
            }
        }

        relative = string.Join('/', parts[1..]);
        return relative.Length > 0;
    }

    /// <summary>
    /// 规范化根目录（补目录分隔符）并解析候选路径，再用 Path.GetRelativePath 判断包含关系，
    /// 而不是比较字符串前缀（避免 Temp 与 TempOther 这类同前缀目录误判）。
    /// </summary>
    internal static string ResolveUnder(string root, string relativePath)
    {
        var rootFull = Path.GetFullPath(root);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;

        var candidate = Path.GetFullPath(
            Path.Combine(rootFull, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        var relative = Path.GetRelativePath(rootFull, candidate);
        if (Path.IsPathRooted(relative) ||
            relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("压缩包包含越界路径");
        }

        return candidate;
    }

    /// <summary>扫描 zip 中央目录，拒绝 Unix 符号链接条目（mode 高四位为 0xA）。</summary>
    private static void RejectZipSymlinks(string archivePath)
    {
        string? symlink = null;

        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var entry in zip.Entries)
            {
                var mode = (entry.ExternalAttributes >> 16) & 0xFFFF;
                if ((mode & 0xF000) == 0xA000)
                {
                    symlink = entry.FullName;
                    break;
                }
            }
        }
        catch (Exception)
        {
            // 不是可读的 zip（7z/rar/tar 等），交给 SharpCompress 解析。
            return;
        }

        if (symlink is not null)
            throw new InvalidDataException("压缩包包含符号链接条目：" + symlink);
    }

    /// <summary>符号链接 / 硬链接等特殊条目一律拒绝，避免解压后写入越界。</summary>
    private static bool IsSpecialEntry(IEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.LinkTarget)) return true;

        // tar 的符号链接：Unix mode 高四位为 0xA（S_IFLNK）。
        return entry is TarEntry tar && (tar.Mode & 0xF000) == 0xA000;
    }

    private static bool TrySplitArtifactName(string name, out string baseName, out bool isBackup)
    {
        var import = name.IndexOf(ImportSuffix, StringComparison.OrdinalIgnoreCase);
        if (import > 0)
        {
            baseName = name[..import];
            isBackup = false;
            return true;
        }

        var backup = name.IndexOf(BackupSuffix, StringComparison.OrdinalIgnoreCase);
        if (backup > 0)
        {
            baseName = name[..backup];
            isBackup = true;
            return true;
        }

        baseName = name;
        isBackup = false;
        return false;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 残留由 CleanupStaleArtifacts 处理
        }
    }

    /// <summary>导出为 zip：只含一个 Livery 目录及其文件。</summary>
    public static string Export(LiveryItem item, string destinationZip)
    {
        var full = Path.GetFullPath(destinationZip);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        // 先写同目录 .tmp，成功后原子替换正式 zip；目标已存在时覆盖，半成品不会留在正式路径。
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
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

            File.Move(temp, full, overwrite: true);
            return full;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略清理失败 */ }
            throw;
        }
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

    private static string Normalize(string? key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        var s = key.Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal)) s = s[2..];
        return s.TrimStart('/');
    }

    /// <summary>
    /// 统一入口：zip/tar/rar 走 ReaderFactory；7z 需要 ArchiveFactory 随机访问，
    /// 用 ExtractAllEntries 包装成同样的 IReader。
    /// </summary>
    private static void WithEntries(string path, Action<IReader> action)
    {
        IArchive? archive = null;
        IReader reader;

        try
        {
            reader = ReaderFactory.OpenReader(path, new ReaderOptions());
        }
        catch (InvalidFormatException)
        {
            archive = ArchiveFactory.OpenArchive(path, new ReaderOptions());
            reader = archive.ExtractAllEntries();
        }

        try
        {
            action(reader);
        }
        finally
        {
            reader.Dispose();
            archive?.Dispose();
        }
    }
}
