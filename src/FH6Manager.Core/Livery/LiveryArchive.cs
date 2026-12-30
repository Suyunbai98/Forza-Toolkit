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
/// EntryPrefix 是归档内定位路径（可含任意层外层目录），FolderName 是最终落地目录名；
/// NestedArchiveChain 是从外层包到该涂装所在子包的条目路径链（外层包为空）。
/// </summary>
public sealed record LiveryPackage(
    string ArchivePath,
    string FolderName,
    string EntryPrefix,
    IReadOnlyList<string> NestedArchiveChain,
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
    public string DisplaySource => NestedArchiveChain.Count == 0
        ? Path.GetFileName(ArchivePath)
        : $"{Path.GetFileName(ArchivePath)} → {string.Join(" → ", NestedArchiveChain)}";
}

public sealed record LiveryReadResult(IReadOnlyList<LiveryPackage> Packages, IReadOnlyList<string> Errors)
{
    public bool HasAny => Packages.Count > 0;
}

public sealed record LiveryImportResult(string FolderName, string DirectoryPath, int FilesWritten, long Bytes);
public sealed record LiveryImportFailure(string FolderName, string Message, Exception Error);
public sealed record LiveryBatchImportResult(IReadOnlyList<LiveryImportResult> Imported, IReadOnlyList<LiveryImportFailure> Failed);

/// <summary>涂装归档解压/预览的配额：单文件 32 MB、全局累计 256 MB、嵌套 3 层、最多 100 个子包、累计最多 5000 条目。</summary>
public sealed record LiveryArchiveLimits(
    long MaxEntryBytes = 32L * 1024 * 1024,
    long MaxTotalBytes = 256L * 1024 * 1024,
    int MaxNestingDepth = 3,
    int MaxNestedArchives = 100,
    int MaxTotalEntries = 5000)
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
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly HashSet<string> BlockedContainerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".lnk",
    };

    private static readonly EnumerationOptions SafeRecurseOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    [GeneratedRegex(@"^Livery_(\d{4})_(\d{14})$", RegexOptions.CultureInvariant)]
    private static partial Regex FolderPattern();

    public static bool IsSupported(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private sealed class ReadContext(LiveryArchiveLimits limits)
    {
        public LiveryArchiveLimits Limits { get; } = limits;
        public long TotalBytes { get; set; }
        public int NestedArchiveCount { get; set; }
        public int TotalEntries { get; set; }
    }

    /// <summary>只读取、不写入；每个读入内存的条目与累计大小受上限约束，并支持多层外层目录与嵌套压缩包。</summary>
    public static LiveryReadResult Read(string archivePath, LiveryArchiveLimits? limits = null)
    {
        limits ??= LiveryArchiveLimits.Default;
        var packages = new List<LiveryPackage>();
        var errors = new List<string>();
        var fileName = Path.GetFileName(archivePath);
        var ctx = new ReadContext(limits);

        try
        {
            using var stream = File.OpenRead(archivePath);
            packages = ReadStream(stream, archivePath, [], 0, ctx, errors);
        }
        catch (Exception ex)
        {
            errors.Add($"{fileName}: 无法打开压缩包（{ex.Message}）");
            return new LiveryReadResult([], errors);
        }

        return new LiveryReadResult(packages, errors);
    }

    private static string DisplaySource(string archivePath, IReadOnlyList<string> chain) =>
        chain.Count == 0
            ? Path.GetFileName(archivePath)
            : $"{Path.GetFileName(archivePath)} → {string.Join(" → ", chain)}";

    /// <summary>递归读取一个归档流（可寻址）。子包异常由父层捕获并记录，不中断同级其它子包。</summary>
    private static List<LiveryPackage> ReadStream(
        Stream stream,
        string archivePath,
        IReadOnlyList<string> chain,
        int depth,
        ReadContext ctx,
        List<string> errors)
    {
        var limits = ctx.Limits;
        var display = DisplaySource(archivePath, chain);
        var filesByPrefix = new Dictionary<string, List<LiveryPackageFile>>(StringComparer.OrdinalIgnoreCase);
        var seenRelativesByPrefix = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var folderByPrefix = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var blobs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var childPackages = new List<LiveryPackage>();
        var sawNestedCandidate = false;
        var sawScattered = false;

        // ZIP 符号链接标记在中央目录 external attributes 里，SharpCompress 流式 Entry 不暴露；
        // 预览阶段先扫一遍，与 Import 保持同样的拒绝标准（对嵌套子包同样生效）。
        RejectZipSymlinks(stream);

        WithEntries(stream, reader =>
        {
            while (reader.MoveToNextEntry())
            {
                if (++ctx.TotalEntries > limits.MaxTotalEntries)
                    throw new InvalidDataException($"压缩包累计条目数超过上限（{limits.MaxTotalEntries} 个）");

                var entry = reader.Entry;
                if (entry.IsDirectory) continue;

                if (IsSpecialEntry(entry))
                    throw new InvalidDataException("压缩包包含符号链接或特殊条目：" + entry.Key);

                // 全段路径安全校验先行（任何层都拒绝绝对路径、..、非法字符与保留名）。
                if (!TryParseEntryParts(entry.Key, out var parts, out var pathError))
                {
                    if (pathError is not null)
                        throw new InvalidDataException($"压缩包包含非法路径条目（{pathError}）：{entry.Key}");
                    continue;
                }

                if (IsGarbageEntry(parts)) continue;

                var folderIdx = FindLiveryFolderIndex(parts);
                if (folderIdx >= 0)
                {
                    if (folderIdx == parts.Length - 1) continue;

                    var entryPrefix = string.Join('/', parts[..(folderIdx + 1)]);
                    var folder = parts[folderIdx];
                    var relative = string.Join('/', parts[(folderIdx + 1)..]);
                    if (relative.Length == 0) continue;

                    ValidateContainerRelativeFile(relative);

                    if (!seenRelativesByPrefix.TryGetValue(entryPrefix, out var seenRelatives))
                        seenRelativesByPrefix[entryPrefix] = seenRelatives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (!seenRelatives.Add(relative))
                        throw new InvalidDataException($"涂装目录 {entryPrefix} 包含大小写重复条目：{relative}");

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
                        var remainingTotal = limits.MaxTotalBytes - ctx.TotalBytes;
                        if (remainingTotal <= 0)
                            throw new InvalidDataException($"累计读取大小超过上限 {limits.MaxTotalBytes} 字节");

                        var data = BoundedStreamCopier.ReadAll(
                            reader.OpenEntryStream(), Math.Min(limits.MaxEntryBytes, remainingTotal), relative);
                        ctx.TotalBytes += data.Length;

                        blobs[entryPrefix + "/" + relative] = data;
                        if (size == 0) size = data.Length;
                    }

                    if (!filesByPrefix.TryGetValue(entryPrefix, out var list))
                    {
                        filesByPrefix[entryPrefix] = list = [];
                        folderByPrefix[entryPrefix] = folder;
                    }

                    list.Add(new LiveryPackageFile(relative, size));
                    continue;
                }

                var entryKey = string.Join('/', parts);
                if (parts.Length == 1 &&
                    (parts[0].Equals(PayloadName, StringComparison.OrdinalIgnoreCase) ||
                     parts[0].Equals(HeaderName, StringComparison.OrdinalIgnoreCase)))
                    sawScattered = true;

                if (!IsSupported(entryKey)) continue;
                sawNestedCandidate = true;

                if (depth + 1 > limits.MaxNestingDepth)
                {
                    errors.Add($"{display} → {entryKey}: 压缩包嵌套层级超过上限（{limits.MaxNestingDepth} 层）");
                    continue;
                }

                if (++ctx.NestedArchiveCount > limits.MaxNestedArchives)
                {
                    errors.Add($"{display} → {entryKey}: 嵌套压缩包数量超过上限（{limits.MaxNestedArchives} 个）");
                    continue;
                }

                byte[] nestedBytes;
                try
                {
                    var remaining = limits.MaxTotalBytes - ctx.TotalBytes;
                    if (remaining <= 0)
                        throw new InvalidDataException($"累计读取大小超过上限 {limits.MaxTotalBytes} 字节");

                    nestedBytes = BoundedStreamCopier.ReadAll(
                        reader.OpenEntryStream(), Math.Min(limits.MaxEntryBytes, remaining), entryKey);
                    ctx.TotalBytes += nestedBytes.Length;
                }
                catch (Exception ex)
                {
                    errors.Add($"{display} → {entryKey}: 无法读取嵌套压缩包（{ex.Message}）");
                    continue;
                }

                var childChain = chain.Append(entryKey).ToArray();
                try
                {
                    using var nested = new MemoryStream(nestedBytes, writable: false);
                    childPackages.AddRange(ReadStream(nested, archivePath, childChain, depth + 1, ctx, errors));
                }
                catch (Exception ex)
                {
                    // 单个子包损坏/加密/非法，仅记录一条错误，不中断同级其它子包。
                    errors.Add($"{display} → {entryKey}: {ex.Message}");
                }
            }
        });

        var result = new List<LiveryPackage>(childPackages);
        foreach (var (prefix, files) in filesByPrefix)
        {
            try
            {
                result.Add(BuildPackage(archivePath, prefix, folderByPrefix[prefix], chain, files, blobs));
            }
            catch (Exception ex)
            {
                errors.Add($"{display}/{prefix}: {ex.Message}");
            }
        }

        if (filesByPrefix.Count == 0 && childPackages.Count == 0 && !sawNestedCandidate)
        {
            errors.Add(sawScattered
                ? $"{display}: 压缩包内为散落涂装文件，缺少 Livery_四位数编号_时间戳 父目录"
                : $"{display}: 压缩包里没有文件");
        }

        return result;
    }

    private static LiveryPackage BuildPackage(
        string archivePath, string entryPrefix, string folder, IReadOnlyList<string> chain,
        List<LiveryPackageFile> files, Dictionary<string, byte[]> blobs)
    {
        if (!FolderPattern().IsMatch(folder))
            throw new FormatException("目录名不符合 Livery_四位数编号_时间戳");

        if (!files.Any(f => f.RelativePath.Equals(PayloadName, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("缺少 C_livery");
        if (!files.Any(f => f.RelativePath.Equals(HeaderName, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("缺少 header");

        if (!blobs.TryGetValue(entryPrefix + "/" + PayloadName, out var payloadBytes))
            throw new FormatException("无法读取 C_livery");

        if (!LiveryCodec.TryDecodeEnvelope(payloadBytes, out var envelope, out var decodeError) || envelope is null)
            throw new FormatException("C_livery 解包失败：" + decodeError);

        var headerInfo = LiveryCodec.ParseHeader(envelope.Payload);
        var carId = headerInfo.CarOrdinal ?? throw new FormatException("涂装文件内没有车号");

        blobs.TryGetValue(entryPrefix + "/" + HeaderName, out var headerBytes);
        var header = headerBytes is null ? null : SaveHeader.Parse(headerBytes);

        var thumbRelative = files
            .Select(f => f.RelativePath)
            .Where(n => n.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ||
                        n.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => n.Contains("bigThumb", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();

        byte[]? thumb = null;
        if (thumbRelative is not null)
            blobs.TryGetValue(entryPrefix + "/" + thumbRelative, out thumb);

        LiveryLibrary.TryParseName(folder, out var containerCarId, out _);

        return new LiveryPackage(
            archivePath, folder, entryPrefix, chain,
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

    private sealed class ImportRequest
    {
        public required LiveryPackage Package;
        public required string TempDirectory;
        public required string TargetDirectory;
        public required bool TargetExisted;
        public int FilesWritten;
        public long BytesWritten;
    }

    private sealed class ArchiveNode
    {
        public List<ImportRequest> Requests { get; } = [];
        public Dictionary<string, ArchiveNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class ImportContext
    {
        public required LiveryArchiveLimits Limits;
        public required Func<bool> GameRunningProbe;
        public required bool AllowWhileGameRunning;
        public required List<LiveryImportResult> Imported;
        public required List<LiveryImportFailure> Failed;
        public HashSet<ImportRequest> FailedRequests { get; } = new();
        public HashSet<ImportRequest> Succeeded { get; } = new();
        public long TotalBytesWritten;
        public long NestedArchiveBytes;
        public int TotalEntries;
    }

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
        var batch = ImportMany([package], location, overwrite, limits, allowWhileGameRunning, gameRunningProbe);
        if (batch.Failed.Count > 0)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(batch.Failed[0].Error).Throw();

        return batch.Imported[0];
    }

    /// <summary>
    /// 批量导入：按 (ArchivePath, NestedArchiveChain) 分组，每个外层/内层归档只打开并顺序扫描一遍，
    /// 命中各 EntryPrefix 的条目分流写入自己的临时目录；单个涂装失败只清理自己的临时目录并记录失败项。
    /// </summary>
    public static LiveryBatchImportResult ImportMany(
        IReadOnlyList<LiveryPackage> packages,
        SaveLocation location,
        bool overwrite = true,
        LiveryArchiveLimits? limits = null,
        bool allowWhileGameRunning = false,
        Func<bool>? gameRunningProbe = null)
    {
        limits ??= LiveryArchiveLimits.Default;
        var ctx = new ImportContext
        {
            Limits = limits,
            GameRunningProbe = gameRunningProbe ?? SaveLocator.IsGameRunning,
            AllowWhileGameRunning = allowWhileGameRunning,
            Imported = [],
            Failed = [],
        };
        if (packages.Count == 0) return new LiveryBatchImportResult(ctx.Imported, ctx.Failed);

        // 入口统一复核游戏运行状态；写盘前对每个涂装还会再次复核。
        if (!allowWhileGameRunning && ctx.GameRunningProbe())
        {
            foreach (var package in packages)
            {
                var ex = new InvalidOperationException("游戏正在运行，请先退出游戏再导入涂装。");
                ctx.Failed.Add(new LiveryImportFailure(package.FolderName, ex.Message, ex));
            }
            return new LiveryBatchImportResult(ctx.Imported, ctx.Failed);
        }

        var root = Path.GetFullPath(location.ContainersRoot);
        CleanupStaleArtifacts(root);

        var roots = new Dictionary<string, ArchiveNode>(StringComparer.OrdinalIgnoreCase);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allRequests = new List<ImportRequest>();

        foreach (var package in packages)
        {
            try
            {
                if (!FolderPattern().IsMatch(package.FolderName))
                    throw new FormatException("涂装目录名不符合 Livery_四位数编号_时间戳");

                var target = ResolveUnder(root, package.FolderName);
                if (File.Exists(target))
                    throw new InvalidOperationException("目标位置已存在同名文件");

                var existed = Directory.Exists(target);
                if (existed && !overwrite) throw new InvalidOperationException("目标涂装已存在");

                if (!seenTargets.Add(target))
                    throw new InvalidOperationException("同批次存在重复涂装目录：" + package.FolderName);

                var entryPrefix = Normalize(package.EntryPrefix).Trim('/');
                if (!seenEntries.Add(entryPrefix))
                    throw new InvalidOperationException("同批次存在重复涂装条目：" + package.EntryPrefix);

                var temp = target + ImportSuffix + Guid.NewGuid().ToString("N")[..6];
                Directory.CreateDirectory(temp);

                var request = new ImportRequest
                {
                    Package = package,
                    TempDirectory = temp,
                    TargetDirectory = target,
                    TargetExisted = existed,
                };
                allRequests.Add(request);

                var outer = Path.GetFullPath(package.ArchivePath);
                if (!roots.TryGetValue(outer, out var node)) roots[outer] = node = new ArchiveNode();
                foreach (var chainEntry in package.NestedArchiveChain)
                {
                    var key = Normalize(chainEntry);
                    if (!node.Children.TryGetValue(key, out var child)) node.Children[key] = child = new ArchiveNode();
                    node = child;
                }

                node.Requests.Add(request);
            }
            catch (Exception ex)
            {
                ctx.Failed.Add(new LiveryImportFailure(package.FolderName, ex.Message, ex));
            }
        }

        foreach (var (archivePath, node) in roots)
        {
            try
            {
                using var stream = File.OpenRead(archivePath);
                ExtractNode(stream, archivePath, node, ctx);
            }
            catch (Exception ex)
            {
                FailNode(node, ex, ctx);
            }
        }

        // 兜底：任何未成功完成的请求都清理临时目录并记录失败。
        foreach (var request in allRequests)
        {
            if (!ctx.Succeeded.Contains(request) && !ctx.FailedRequests.Contains(request))
                FailRequest(request, new InvalidOperationException("导入未完成"), ctx);
        }

        return new LiveryBatchImportResult(ctx.Imported, ctx.Failed);
    }

    private static void ExtractNode(Stream stream, string archivePath, ArchiveNode node, ImportContext ctx)
    {
        RejectZipSymlinks(stream);

        var byPrefix = new Dictionary<string, ImportRequest>(StringComparer.OrdinalIgnoreCase);
        var seenRelativesByPrefix = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var request in node.Requests)
        {
            if (ctx.FailedRequests.Contains(request)) continue;
            var key = Normalize(request.Package.EntryPrefix).Trim('/');
            byPrefix[key] = request;
            seenRelativesByPrefix[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        WithEntries(stream, reader =>
        {
            while (reader.MoveToNextEntry())
            {
                if (++ctx.TotalEntries > ctx.Limits.MaxTotalEntries)
                    throw new InvalidDataException($"压缩包累计条目数超过上限（{ctx.Limits.MaxTotalEntries} 个）");

                var entry = reader.Entry;
                if (entry.IsDirectory) continue;

                if (IsSpecialEntry(entry))
                    throw new InvalidDataException("压缩包包含符号链接或特殊条目：" + entry.Key);

                if (!TryParseEntryParts(entry.Key, out var parts, out var pathError))
                {
                    if (pathError is not null)
                        throw new InvalidDataException($"压缩包包含非法路径条目（{pathError}）：{entry.Key}");
                    continue;
                }

                if (IsGarbageEntry(parts)) continue;

                var folderIdx = FindLiveryFolderIndex(parts);
                if (folderIdx >= 0)
                {
                    if (folderIdx == parts.Length - 1) continue;

                    var prefix = string.Join('/', parts[..(folderIdx + 1)]);
                    if (!byPrefix.TryGetValue(prefix, out var request) || ctx.FailedRequests.Contains(request)) continue;

                    var relative = string.Join('/', parts[(folderIdx + 1)..]);
                    if (relative.Length == 0) continue;

                    try
                    {
                        ValidateContainerRelativeFile(relative);
                        if (!seenRelativesByPrefix[prefix].Add(relative))
                            throw new InvalidDataException($"涂装目录 {prefix} 包含大小写重复条目：{relative}");

                        var destination = ResolveUnder(request.TempDirectory, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                        var remainingTotal = ctx.Limits.MaxTotalBytes - (ctx.TotalBytesWritten + ctx.NestedArchiveBytes);
                        if (remainingTotal <= 0)
                            throw new InvalidDataException($"累计解压大小超过上限 {ctx.Limits.MaxTotalBytes} 字节");

                        using (var input = reader.OpenEntryStream())
                        using (var output = File.Create(destination))
                        {
                            var written = BoundedStreamCopier.Copy(
                                input, output, Math.Min(ctx.Limits.MaxEntryBytes, remainingTotal), relative);
                            ctx.TotalBytesWritten += written;
                            request.BytesWritten += written;
                            request.FilesWritten++;
                        }
                    }
                    catch (Exception ex)
                    {
                        FailRequest(request, ex, ctx);
                    }

                    continue;
                }

                var entryKey = string.Join('/', parts);
                if (!IsSupported(entryKey)) continue;
                if (!node.Children.TryGetValue(entryKey, out var childNode)) continue;

                try
                {
                    var remaining = ctx.Limits.MaxTotalBytes - (ctx.TotalBytesWritten + ctx.NestedArchiveBytes);
                    if (remaining <= 0)
                        throw new InvalidDataException($"累计读取大小超过上限 {ctx.Limits.MaxTotalBytes} 字节");

                    byte[] nestedBytes;
                    using (var input = reader.OpenEntryStream())
                        nestedBytes = BoundedStreamCopier.ReadAll(input, Math.Min(ctx.Limits.MaxEntryBytes, remaining), entryKey);
                    ctx.NestedArchiveBytes += nestedBytes.Length;

                    using var nested = new MemoryStream(nestedBytes, writable: false);
                    ExtractNode(nested, archivePath, childNode, ctx);
                }
                catch (Exception ex)
                {
                    FailNode(childNode, ex, ctx);
                }
            }
        });

        // 本层请求的所有条目扫描结束：逐个验证临时目录、复核车号与游戏状态，再原子替换正式目录。
        foreach (var request in node.Requests)
        {
            if (ctx.FailedRequests.Contains(request)) continue;

            try
            {
                VerifyExtracted(request.TempDirectory, request.Package.Files);

                var payloadPath = Path.Combine(request.TempDirectory, PayloadName);
                if (!File.Exists(payloadPath)) throw new InvalidDataException("压缩包缺少 C_livery");
                if (!LiveryCodec.TryDecodeEnvelope(File.ReadAllBytes(payloadPath), out var envelope, out var decodeError))
                    throw new InvalidDataException("C_livery 校验失败：" + decodeError);
                var headerInfo = LiveryCodec.ParseHeader(envelope!.Payload);
                if (headerInfo.CarOrdinal != request.Package.CarId)
                    throw new InvalidDataException("导入后车号与预览不一致");

                if (!ctx.AllowWhileGameRunning && ctx.GameRunningProbe())
                    throw new InvalidOperationException("游戏正在运行，请先退出游戏再导入涂装。");

                ReplaceDirectory(request.TempDirectory, request.TargetDirectory, request.TargetExisted);
                ctx.Imported.Add(new LiveryImportResult(
                    request.Package.FolderName, request.TargetDirectory, request.FilesWritten, request.BytesWritten));
                ctx.Succeeded.Add(request);
            }
            catch (Exception ex)
            {
                FailRequest(request, ex, ctx);
            }
        }
    }

    private static void FailRequest(ImportRequest request, Exception ex, ImportContext ctx)
    {
        if (!ctx.FailedRequests.Add(request)) return;
        ctx.Failed.Add(new LiveryImportFailure(request.Package.FolderName, ex.Message, ex));
        TryDeleteDirectory(request.TempDirectory);
    }

    private static void FailNode(ArchiveNode node, Exception ex, ImportContext ctx)
    {
        foreach (var request in node.Requests) FailRequest(request, ex, ctx);
        foreach (var child in node.Children.Values) FailNode(child, ex, ctx);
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
    /// 校验并拆分归档条目路径的所有段（绝对路径、空段、.、..、控制字符、非法字符、保留名）。
    /// 返回 false 且 error 非空表示路径非法；error 为空表示可静默忽略。
    /// </summary>
    private static bool TryParseEntryParts(string? key, out string[] parts, out string? error)
    {
        parts = [];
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

        var parsed = normalized.Split('/');
        foreach (var part in parsed)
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

        parts = parsed;
        return true;
    }

    private static int FindLiveryFolderIndex(string[] parts)
    {
        for (var i = 0; i < parts.Length; i++)
            if (FolderPattern().IsMatch(parts[i])) return i;
        return -1;
    }

    /// <summary>macOS 资源叉目录与操作系统垃圾文件：静默忽略，不报错也不计入清单。</summary>
    private static bool IsGarbageEntry(string[] parts)
    {
        if (parts.Any(p => p.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))) return true;
        var name = parts[^1];
        return name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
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

    /// <summary>扫描 zip 中央目录，拒绝 Unix 符号链接条目（mode 高四位为 0xA）。流必须可寻址，结束后复位 Position。</summary>
    private static void RejectZipSymlinks(Stream stream)
    {
        var start = stream.Position;
        string? symlink = null;

        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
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
        }
        finally
        {
            try { stream.Position = start; } catch { /* 忽略 */ }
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

    private static void ValidateContainerRelativeFile(string relative)
    {
        if (relative.Contains('/'))
            throw new InvalidDataException("Xbox 涂装容器不允许嵌套子目录：" + relative);

        var ext = Path.GetExtension(relative);
        if (!string.IsNullOrEmpty(ext) && BlockedContainerExtensions.Contains(ext))
            throw new InvalidDataException("禁止向存档容器写入可执行文件：" + relative);
    }

    /// <summary>导出为 zip：只含一个 Livery 目录及其文件（跳过 NTFS 重解析点）。</summary>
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
                foreach (var file in Directory.EnumerateFiles(item.DirectoryPath, "*", SafeRecurseOptions))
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
    /// 用 ExtractAllEntries 包装成同样的 IReader。失败时复位可寻址流后再回退。
    /// </summary>
    private static void WithEntries(Stream stream, Action<IReader> action)
    {
        var start = stream.Position;
        IArchive? archive = null;
        IReader reader;

        try
        {
            reader = ReaderFactory.OpenReader(stream, new ReaderOptions());
        }
        catch (InvalidFormatException)
        {
            try { if (stream.CanSeek) stream.Position = start; } catch { /* 忽略 */ }
            archive = ArchiveFactory.OpenArchive(stream, new ReaderOptions());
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
