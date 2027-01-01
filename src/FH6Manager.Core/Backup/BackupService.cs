using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FH6Manager.Core.IO;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Backup;

/// <summary>
/// 单槽位备份（zip 压缩包）：每个存档配置只保留最近一次备份。
/// 写入流程：暂存 zip → 从 zip 重新计算哈希校验 → 原子替换旧 zip。
/// 恢复后逐文件比对哈希，保证与备份逐字节一致。
/// </summary>
public sealed class BackupService
{
    public const string Schema = "fh6.backup/2";
    public const string ManifestEntry = "manifest.json";
    public const string SaveFolder = "ContainersRoot";

    /// <summary>压缩包内存档路径前缀：&lt;存档名&gt;/&lt;版本号&gt;/ContainersRoot/</summary>
    public static string SavePrefix(BackupManifest manifest) =>
        $"{manifest.ProfileKey}/{manifest.VersionFolder}/{SaveFolder}/";
    public const string PlatformPrefix = "platform/";
    public const string RestoreReadmeName = "恢复说明.txt";

    private static readonly EnumerationOptions SafeRecurseOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public BackupService(string? root = null, Func<bool>? isGameRunning = null)
    {
        Root = root ?? DefaultRoot;
        _isGameRunning = isGameRunning ?? SaveLocator.IsGameRunning;
    }

    /// <summary>实时检测游戏是否运行；可注入用于测试（默认调用 SaveLocator.IsGameRunning）。</summary>
    private readonly Func<bool> _isGameRunning;

    public string Root { get; }

    private void EnsureGameNotRunning(string action = "恢复")
    {
        if (_isGameRunning())
            throw new InvalidOperationException($"游戏正在运行，已阻止{action}。请先退出游戏。");
    }

    public static string DefaultRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("FH6_BACKUP_ROOT");
            if (!string.IsNullOrWhiteSpace(custom)) return custom;
            return Path.Combine(ResolveAppRoot(), "备份");
        }
    }

    private static string ResolveAppRoot()
    {
        var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        if (string.Equals(Path.GetFileName(baseDir), "程序", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(baseDir);
            if (!string.IsNullOrEmpty(parent) &&
                (File.Exists(Path.Combine(parent, "启动 FH6 工具箱.exe")) ||
                 Directory.Exists(Path.Combine(parent, "数据"))))
            {
                return parent;
            }
        }

        return baseDir;
    }

    private static string LegacyBackupRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FH6Manager", "Backups");

    public string ArchivePath(string profileKey) => Path.Combine(Root, Sanitize(profileKey) + ".zip");

    /// <summary>解析已存在备份路径：若软件目录 备份/ 尚无该槽位而旧目录 Documents\FH6Manager\Backups 存在，支持自动迁移或回退读取。</summary>
    private string ResolveExistingArchivePath(string profileKey)
    {
        var primary = ArchivePath(profileKey);
        if (File.Exists(primary)) return primary;

        if (!string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(DefaultRoot)),
                StringComparison.OrdinalIgnoreCase))
            return primary;

        var legacy = Path.Combine(LegacyBackupRoot, Sanitize(profileKey) + ".zip");
        if (!File.Exists(legacy)) return primary;

        try
        {
            Directory.CreateDirectory(Root);
            File.Copy(legacy, primary, overwrite: false);
            return primary;
        }
        catch (Exception)
        {
            return legacy;
        }
    }

    public BackupSummary? Get(string profileKey)
    {
        var path = ResolveExistingArchivePath(profileKey);
        if (!File.Exists(path)) return null;

        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = ReadManifest(zip);
            if (manifest is null) return null;
            return new BackupSummary(profileKey, path, new FileInfo(path).Length, manifest);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public BackupSummary Create(SaveProfile profile, Action<string>? progress = null, bool allowWhileRunning = false)
    {
        if (!allowWhileRunning)
            EnsureGameNotRunning("备份");

        Directory.CreateDirectory(Root);
        var destination = ArchivePath(profile.Key);
        var temp = destination + ".tmp-" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            var files = EnumerateRelativeFiles(profile.Location.ContainersRoot)
                .Select(rel => (Relative: rel, Full: Path.Combine(profile.Location.ContainersRoot, rel)))
                .ToList();

            // 单遍流式：读取源文件的同时写入 ZIP 并计算 SHA-256，源盘读 I/O 由两遍降为一遍。
            var entries = new List<BackupFileEntry>(files.Count);
            long total = 0;
            BackupManifest manifest;
            var entryPrefix = $"{profile.Key}/{profile.Location.VersionFolder}/{SaveFolder}/";
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);

            try
            {
                using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    var written = 0;
                    foreach (var (relative, full) in files)
                    {
                        var normalized = relative.Replace('\\', '/');
                        var entry = zip.CreateEntry(entryPrefix + normalized, CompressionFor(normalized));
                        using var entryStream = entry.Open();
                        using var fileStream = File.OpenRead(full);
                        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                        long length = 0;
                        int read;
                        while ((read = fileStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            hash.AppendData(buffer, 0, read);
                            entryStream.Write(buffer, 0, read);
                            length += read;
                        }

                        entries.Add(new BackupFileEntry(normalized, length,
                            Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()));
                        total += length;
                        if (++written % 50 == 0) progress?.Invoke($"打包 {written}/{files.Count} 个文件…");
                    }

                    // 数据文件归档完毕后，一次性装配 manifest 与恢复说明并尾推入 ZIP。
                    manifest = new BackupManifest(
                        Schema, profile.Key, profile.AccountId, profile.Location.SaveVersion,
                        profile.Location.VersionFolder, entries.Count, total, DateTimeOffset.Now,
                        BackupValidation.ComputeFingerprint(entries), entries);

                    WriteEntry(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
                    WriteEntry(zip, RestoreReadmeName, Encoding.UTF8.GetBytes(BuildRestoreReadme(profile, manifest)));

                    WriteDirectoryEntries(zip, profile, files);
                    CopyTopLevelJson(profile, zip);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            if (!allowWhileRunning)
                EnsureGameNotRunning("备份");

            progress?.Invoke("校验压缩包…");
            var verification = VerifyArchive(temp, manifest);
            if (!verification.Ok)
                throw new InvalidDataException($"新备份校验失败：{verification}");

            ReplaceArchive(temp, destination);

            if (!profile.Key.EndsWith(".prerestore", StringComparison.OrdinalIgnoreCase))
            {
                var stale = ArchivePath(profile.Key + ".prerestore");
                if (File.Exists(stale))
                {
                    try { File.Delete(stale); } catch { /* 忽略 */ }
                }
            }

            var legacy = Path.Combine(Root, Sanitize(profile.Key));
            if (Directory.Exists(legacy))
            {
                try { Directory.Delete(legacy, recursive: true); } catch { /* 忽略 */ }
            }

            progress?.Invoke($"完成：{entries.Count} 个文件 / {total / 1024.0 / 1024:0.0} MB");
            return new BackupSummary(profile.Key, destination, new FileInfo(destination).Length, manifest);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
            throw;
        }
    }

    /// <summary>
    /// 分级压缩：涂装/图片/归档等已压缩资产直接存储（省 CPU），
    /// 其余文本与二进制数据用 Fastest 低延迟压缩。
    /// </summary>
    private static CompressionLevel CompressionFor(string relative)
    {
        var name = Path.GetFileName(relative);
        var ext = Path.GetExtension(relative);
        if (name.Equals("C_livery", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return CompressionLevel.NoCompression;

        return CompressionLevel.Fastest;
    }

    /// <summary>替换旧备份；文件被 7-Zip / 预览器等占用时重试，仍失败给出可读提示。</summary>
    private static void ReplaceArchive(string temp, string destination)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temp, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 5)
                    throw new IOException(
                        "备份文件被其他程序占用（例如 7-Zip、资源管理器预览窗格）。请关闭后重试；原有备份未被修改。", ex);

                Thread.Sleep(400);
            }
        }
    }

    private static BackupVerification VerifyArchive(string archivePath, BackupManifest manifest)
    {
        try
        {
            using var zip = ZipFile.OpenRead(archivePath);
            return VerifyZip(zip, manifest);
        }
        catch (Exception ex)
        {
            return new BackupVerification(false, manifest.Files.Count, 0, 0, [ex.Message]);
        }
    }

    public BackupVerification Verify(string profileKey)
    {
        var path = ResolveExistingArchivePath(profileKey);
        if (!File.Exists(path)) return new BackupVerification(false, 0, 0, 0, ["备份不存在"]);

        try
        {
            using var zip = ZipFile.OpenRead(path);
            var manifest = ReadManifest(zip);
            if (manifest is null) return new BackupVerification(false, 0, 0, 0, ["manifest 损坏"]);
            return VerifyZip(zip, manifest);
        }
        catch (Exception ex)
        {
            return new BackupVerification(false, 0, 0, 0, [ex.Message]);
        }
    }

    /// <summary>
    /// 把压缩包恢复到存档目录（镜像：备份里没有的文件会被移除）。
    /// 先解压到独立暂存目录并逐文件哈希校验，再用“旧文件移入回滚目录 → 暂存文件移入正式位置”
    /// 的事务方式替换；任一步失败会回滚已做的修改。
    /// 返回值区分 完全成功 / 已回滚 / 回滚失败 三种结果。
    /// </summary>
    public RestoreResult Restore(SaveProfile profile, Action<string>? progress = null)
    {
        // profile.GameRunning 只是枚举配置时的快照，不能作为是否安全的依据；入口先实时检测。
        EnsureGameNotRunning();

        var archive = ResolveExistingArchivePath(profile.Key);
        if (!File.Exists(archive)) throw new InvalidOperationException("没有可用的备份");

        BackupManifest manifest;
        using (var check = ZipFile.OpenRead(archive))
        {
            manifest = ReadManifest(check) ?? throw new InvalidDataException("备份 manifest 损坏");

            // 恢复前先做结构校验：清单字段、路径、哈希格式、ZIP 条目一一对应、账号/版本关联。
            var errors = BackupValidation.ValidateForRestore(profile, manifest, check);
            if (errors.Count > 0)
                throw new InvalidDataException("备份校验未通过，已阻止恢复：" + string.Join("；", errors));
        }

        // 实时复核 current 软链接当前指向的版本目录未在运行期发生云同步切换。
        if (!string.IsNullOrWhiteSpace(profile.Location.CurrentLink) && Directory.Exists(profile.Location.CurrentLink))
        {
            FileSystemInfo? resolved = null;
            try { resolved = new DirectoryInfo(profile.Location.CurrentLink).ResolveLinkTarget(returnFinalTarget: true); }
            catch (Exception) { /* 非链接或无权限时交由后续路径检查处理 */ }

            if (resolved is not null)
            {
                var activeVersion = Path.GetFileName(Path.TrimEndingDirectorySeparator(resolved.FullName));
                if (!string.Equals(activeVersion, profile.Location.VersionFolder, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"存档当前版本目录已变更（期望 {profile.Location.VersionFolder}，当前 {activeVersion}），请刷新后重试。");
            }
        }

        // 创建快照前再实时复核一次：校验备份可能耗时，期间游戏可能被启动。
        EnsureGameNotRunning();

        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.Location.ContainersRoot));
        EnsureTargetNotReparsePoint(target);
        var parent = Path.GetDirectoryName(target)
            ?? throw new InvalidOperationException("无法确定存档目录的上级路径");

        // 保护唯一 .prerestore.zip 快照：若存在未解决的 .rollback 救援目录且原快照已存在，改写带时间戳快照绝不覆盖。
        var preRestoreKey = profile.Key + ".prerestore";
        var hasUnresolvedRollback = Directory.Exists(parent) &&
            Directory.EnumerateDirectories(parent, ".fh6restore-*.rollback").Any();
        if (hasUnresolvedRollback && File.Exists(ArchivePath(preRestoreKey)))
            preRestoreKey = $"{profile.Key}.prerestore-{DateTime.Now:yyyyMMddHHmmss}";

        // 恢复前快照当前状态（即使后续回滚失败，也有整包可人工恢复）
        SafeProgress(progress, "保存当前状态快照…");
        var preRestore = Create(profile with { Key = preRestoreKey }, msg => SafeProgress(progress, msg)).ArchivePath;

        var token = Guid.NewGuid().ToString("N")[..8];
        var staging = Path.Combine(parent, ".fh6restore-" + token + ".staging");
        var rollback = Path.Combine(parent, ".fh6restore-" + token + ".rollback");

        var targetPrefix = target + Path.DirectorySeparatorChar;
        if (staging.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase) ||
            rollback.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("内部保护触发：暂存/回滚目录不得位于存档目录内部。");

        CleanupStaleRestoreArtifacts(parent);

        try
        {
            SafeProgress(progress, "解压到暂存目录并校验…");
            Directory.CreateDirectory(staging);

            try
            {
                ExtractToStaging(archive, manifest, staging, progress);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // 还没动正式目录：明确告知存档未被修改，并给出快照位置。
                throw new InvalidDataException(
                    $"备份内容解压/校验失败，存档未被修改。恢复前快照：{preRestore}。原因：{ex.Message}", ex);
            }

            // 真正开始改存档目录前的最后一道实时保护（不进入回滚流程，直接抛出）。
            EnsureGameNotRunning();

            var applied = new List<AppliedChange>();
            var existingDirs = Directory.Exists(target)
                ? new HashSet<string>(
                    Directory.EnumerateDirectories(target, "*", SafeRecurseOptions),
                    StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var deleted = ApplyStaged(manifest, staging, target, rollback, applied, progress);

                SafeProgress(progress, "比对恢复结果…");
                VerifyTarget(manifest, target);
                RemoveEmptyDirectories(target);

                TryDeleteDirectory(rollback);
                return new RestoreResult(manifest.Files.Count, deleted, manifest.Files.Count,
                    preRestore, RestoreOutcome.Success);
            }
            catch (Exception ex)
            {
                SafeProgress(progress, "恢复失败，正在回滚…");
                var rollbackErrors = RollbackChanges(applied);
                RemoveCreatedEmptyDirectories(target, existingDirs);

                if (rollbackErrors.Count == 0)
                {
                    TryDeleteDirectory(rollback);
                    return new RestoreResult(0, 0, 0, preRestore, RestoreOutcome.RolledBack, ex.Message);
                }

                return new RestoreResult(0, 0, 0, preRestore, RestoreOutcome.RollbackFailed,
                    $"{ex.Message}；回滚错误：{string.Join("；", rollbackErrors)}", rollback);
            }
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static void SafeProgress(Action<string>? progress, string message)
    {
        if (progress is null) return;
        try { progress(message); }
        catch { /* 进度回调绝不得中断备份/回滚事务 */ }
    }

    private enum AppliedChangeKind
    {
        Created,
        Overwritten,
        Deleted,
    }

    private sealed record AppliedChange(AppliedChangeKind Kind, string TargetPath, string? RollbackPath);

    /// <summary>
    /// 把备份内容完整解压到暂存目录，并逐文件校验大小与 SHA-256。
    /// 写入按清单 file.Bytes 限流（不信任 ZIP 中央目录的 entry.Length），超限立即中断。
    /// </summary>
    internal static void ExtractToStaging(
        string archivePath, BackupManifest manifest, string staging, Action<string>? progress)
    {
        var root = Path.GetFullPath(staging);
        var count = 0;

        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var file in manifest.Files)
        {
            if (!BackupValidation.TryNormalizeRelativePath(file.Path, out var relative, out var reason))
                throw new InvalidDataException($"清单路径非法（{reason}）：{file.Path}");

            var entry = zip.GetEntry(SavePrefix(manifest) + relative)
                ?? throw new InvalidDataException("备份缺少条目: " + file.Path);

            var destination = BackupValidation.ResolveTarget(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            using (var input = entry.Open())
            using (var output = File.Create(destination))
                BoundedStreamCopier.Copy(input, output, file.Bytes, $"备份条目 {relative}");

            if (new FileInfo(destination).Length != file.Bytes)
                throw new InvalidDataException("备份条目大小不一致：" + relative);
            if (!string.Equals(HashFile(destination), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("备份条目哈希不一致：" + relative);

            if (++count % 200 == 0) SafeProgress(progress, $"校验 {count}/{manifest.Files.Count} 个文件…");
        }
    }

    /// <summary>
    /// 事务式应用：多余文件与将被覆盖的旧文件先移到回滚目录，再把暂存文件移入正式位置。
    /// 返回从当前存档中移除的文件数。
    /// </summary>
    private static int ApplyStaged(
        BackupManifest manifest, string staging, string target, string rollback,
        List<AppliedChange> applied, Action<string>? progress)
    {
        EnsureTargetNotReparsePoint(target);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(rollback);

        // 绝不穿透存档目录内用户或外部工具放入的符号链接/目录联接（ReparsePoint）。
        EnsureNoReparsePointSubdirectories(target);

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!BackupValidation.TryNormalizeRelativePath(file.Path, out var relative, out _))
                throw new InvalidDataException("清单路径非法：" + file.Path);
            wanted.Add(relative);
        }

        var deleted = 0;
        foreach (var existing in EnumerateRelativeFiles(target).ToList())
        {
            var relative = existing.Replace('\\', '/');
            if (relative.Split('/').Any(seg => seg.StartsWith(".fh6restore-", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (wanted.Contains(relative)) continue;

            var from = Path.Combine(target, existing);
            var to = Path.Combine(rollback, "deleted", relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Move(from, to);
            applied.Add(new AppliedChange(AppliedChangeKind.Deleted, from, to));
            deleted++;
        }

        foreach (var file in manifest.Files)
        {
            if (!BackupValidation.TryNormalizeRelativePath(file.Path, out var relative, out _))
                throw new InvalidDataException("清单路径非法：" + file.Path);

            var staged = BackupValidation.ResolveTarget(staging, relative);
            if (!File.Exists(staged)) throw new InvalidDataException("暂存目录缺少文件：" + relative);

            var destination = BackupValidation.ResolveTarget(target, relative);
            EnsureParentChainHasNoReparsePoints(target, destination);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            if (File.Exists(destination))
            {
                var backupPath = Path.Combine(rollback, "overwritten",
                    relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                File.Move(destination, backupPath);
                applied.Add(new AppliedChange(AppliedChangeKind.Overwritten, destination, backupPath));
            }
            else
            {
                applied.Add(new AppliedChange(AppliedChangeKind.Created, destination, null));
            }

            File.Move(staged, destination);
            if (applied.Count % 200 == 0) SafeProgress(progress, $"写入 {applied.Count} 个文件…");
        }

        return deleted;
    }

    /// <summary>按相反顺序撤销已应用的修改；返回无法撤销的条目。</summary>
    private static List<string> RollbackChanges(List<AppliedChange> applied)
    {
        var errors = new List<string>();

        for (var i = applied.Count - 1; i >= 0; i--)
        {
            var change = applied[i];
            try
            {
                switch (change.Kind)
                {
                    case AppliedChangeKind.Created:
                        if (File.Exists(change.TargetPath)) File.Delete(change.TargetPath);
                        break;

                    case AppliedChangeKind.Overwritten:
                        if (File.Exists(change.TargetPath)) File.Delete(change.TargetPath);
                        Directory.CreateDirectory(Path.GetDirectoryName(change.TargetPath)!);
                        File.Move(change.RollbackPath!, change.TargetPath);
                        break;

                    case AppliedChangeKind.Deleted:
                        Directory.CreateDirectory(Path.GetDirectoryName(change.TargetPath)!);
                        File.Move(change.RollbackPath!, change.TargetPath);
                        break;
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{change.TargetPath}: {ex.Message}");
            }
        }

        return errors;
    }

    private static void VerifyTarget(BackupManifest manifest, string target)
    {
        var mismatched = 0;
        foreach (var file in manifest.Files)
        {
            if (!BackupValidation.TryNormalizeRelativePath(file.Path, out var relative, out _))
            {
                mismatched++;
                continue;
            }

            var path = BackupValidation.ResolveTarget(target, relative);
            if (!File.Exists(path) ||
                !string.Equals(HashFile(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                mismatched++;
        }

        if (mismatched > 0)
            throw new InvalidDataException($"恢复后有 {mismatched} 个文件与备份不一致");
    }

    /// <summary>
    /// 清理异常退出留下的 .fh6restore-*.staging 暂存目录（超过 1 小时）。
    /// .rollback 是回滚失败时留给用户人工恢复的救援数据，绝不在这里自动删除；
    /// 只有恢复成功或回滚成功时才主动删除对应回滚目录。
    /// </summary>
    public static int CleanupStaleRestoreArtifacts(string parentDirectory, TimeSpan? olderThan = null)
    {
        if (!Directory.Exists(parentDirectory)) return 0;

        var cutoff = DateTime.UtcNow - (olderThan ?? TimeSpan.FromHours(1));
        var removed = 0;

        foreach (var dir in Directory.EnumerateDirectories(parentDirectory, ".fh6restore-*.staging"))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) > cutoff) continue;
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch
            {
                // 单个目录删不掉不影响恢复
            }
        }

        return removed;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 残留由 CleanupStaleRestoreArtifacts 处理
        }
    }

    /// <summary>把备份压缩包复制到指定目录（网盘/移动硬盘）。</summary>
    public string Export(string profileKey, string destinationFile)
    {
        var source = ResolveExistingArchivePath(profileKey);
        if (!File.Exists(source)) throw new InvalidOperationException("没有可导出的备份");

        var full = Path.GetFullPath(destinationFile);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (string.Equals(full, Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase))
            return full;

        File.Copy(source, full, overwrite: true);
        return full;
    }

    private static BackupVerification VerifyZip(ZipArchive zip, BackupManifest? manifest)
    {
        if (manifest is null)
            return new BackupVerification(false, 0, 0, 0, ["备份 manifest 缺失或损坏"]);

        var structural = BackupValidation.ValidateManifest(manifest).ToList();
        structural.AddRange(BackupValidation.ValidateZipEntries(zip, manifest));
        if (structural.Count > 0)
            return new BackupVerification(false, manifest.Files.Count, 0, 0, structural.Take(10).ToList());

        var missing = 0;
        var mismatched = 0;
        var errors = new List<string>();

        foreach (var entry in manifest.Files)
        {
            var zipEntry = zip.GetEntry(SavePrefix(manifest) + entry.Path);
            if (zipEntry is null)
            {
                missing++;
                if (errors.Count < 10) errors.Add("缺失: " + entry.Path);
                continue;
            }

            try
            {
                using var stream = zipEntry.Open();
                if (!TryHashBounded(stream, entry.Bytes, out var hash))
                {
                    mismatched++;
                    if (errors.Count < 10) errors.Add("大小越界或不一致: " + entry.Path);
                    continue;
                }

                if (!string.Equals(hash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    mismatched++;
                    if (errors.Count < 10) errors.Add("不一致: " + entry.Path);
                }
            }
            catch (Exception ex)
            {
                mismatched++;
                if (errors.Count < 10) errors.Add($"{entry.Path}: {ex.Message}");
            }
        }

        return new BackupVerification(missing == 0 && mismatched == 0, manifest.Files.Count, missing, mismatched, errors);
    }

    private static bool TryHashBounded(Stream stream, long expectedBytes, out string hashHex)
    {
        hashHex = string.Empty;
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BoundedStreamCopier.BufferSize);
        long total = 0;
        try
        {
            while (true)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;
                total += read;
                if (total > expectedBytes) return false;
                hasher.AppendData(buffer, 0, read);
            }

            if (total != expectedBytes) return false;
            hashHex = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static BackupManifest? ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestEntry);
        if (entry is null) return null;
        var bytes = BoundedStreamCopier.ReadAll(entry.Open(), 32L * 1024 * 1024, ManifestEntry);
        return JsonSerializer.Deserialize<BackupManifest>(bytes, Json);
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static IEnumerable<string> EnumerateRelativeFiles(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SafeRecurseOptions))
            yield return Path.GetRelativePath(root, file);
    }

    private static void EnsureTargetNotReparsePoint(string target)
    {
        if (Directory.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(
                $"存档根目录本身是符号链接或目录联接（ReparsePoint），已拒绝恢复：{target}");
    }

    private static void EnsureNoReparsePointSubdirectories(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var dir in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(".fh6restore-", StringComparison.OrdinalIgnoreCase)) continue;
                var attrs = File.GetAttributes(dir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(
                        $"存档目录内检测到符号链接或目录联接（ReparsePoint），已拒绝恢复；请先手动移除后再试：{dir}");
                pending.Push(dir);
            }
        }
    }

    private static void EnsureParentChainHasNoReparsePoints(string root, string destination)
    {
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var dir = Path.GetDirectoryName(Path.GetFullPath(destination));
        while (!string.IsNullOrEmpty(dir) &&
               dir.Length > normalizedRoot.Length &&
               dir.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"目标父目录包含重解析点，已拒绝写入：{dir}");
            dir = Path.GetDirectoryName(dir);
        }
    }

    private static void RemoveCreatedEmptyDirectories(string root, HashSet<string> existingDirs)
    {
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SafeRecurseOptions)
                     .OrderByDescending(d => d.Length))
        {
            if (existingDirs.Contains(dir)) continue;
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception)
            {
                // 忽略
            }
        }
    }

    /// <summary>
    /// 目录条目：让压缩包和手动备份一样能直接看到目录树，
    /// 其中 current 是平台软链接，只留一个空目录占位，不递归、不跟随。
    /// </summary>
    private static void WriteDirectoryEntries(ZipArchive zip, SaveProfile profile, List<(string Relative, string Full)> files)
    {
        var key = profile.Key;
        var version = profile.Location.VersionFolder;
        var dirs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            key + "/",
            $"{key}/{version}/",
            $"{key}/{version}/{SaveFolder}/",
            $"{key}/current/",
        };

        foreach (var (relative, _) in files)
        {
            var dir = Path.GetDirectoryName(relative.Replace('/', '\\'));
            while (!string.IsNullOrEmpty(dir))
            {
                dirs.Add($"{key}/{version}/{SaveFolder}/" + dir.Replace('\\', '/') + "/");
                dir = Path.GetDirectoryName(dir);
            }
        }

        foreach (var dir in dirs)
        {
            var entry = zip.CreateEntry(dir, CompressionLevel.NoCompression);
            entry.ExternalAttributes = 0x10; // DOS 目录属性
        }
    }

    private const long MaxTopLevelJsonBytes = 4L * 1024 * 1024;

    private static void CopyTopLevelJson(SaveProfile profile, ZipArchive zip)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(profile.Location.PgsUserRoot, "*.json", SearchOption.TopDirectoryOnly))
            {
                var info = new FileInfo(file);
                if (info.Length > MaxTopLevelJsonBytes) continue;
                var name = $"{profile.Key}/{Path.GetFileName(file)}";
                WriteEntry(zip, name, File.ReadAllBytes(file));
            }
        }
        catch (Exception)
        {
            // 平台元数据缺失不影响存档本体
        }
    }

    private static void RemoveEmptyDirectories(string root)
    {
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SafeRecurseOptions)
                     .OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            catch (Exception)
            {
                // 忽略
            }
        }
    }

    public static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static string Sanitize(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(key.Length);
        foreach (var ch in key) sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        return sb.ToString();
    }

    private static string BuildRestoreReadme(SaveProfile profile, BackupManifest manifest) => $"""
FH6 Manager 存档备份 — 恢复说明
================================

存档     : {profile.Key}
账号     : {profile.AccountId}
版本目录 : {manifest.VersionFolder}
备份时间 : {manifest.CreatedAt:yyyy-MM-dd HH:mm:ss}
文件数量 : {manifest.FileCount}
原始大小 : {manifest.TotalBytes / 1024.0 / 1024:0.0} MB
指纹     : {manifest.Fingerprint}

压缩包结构（和手动备份一致）
  {profile.Key}/
    {manifest.VersionFolder}/ContainersRoot/   ← 整份存档
    *.json                                     ← 平台元数据

手动恢复（三步）
1. 完全退出游戏。
2. 把压缩包里的整个 {profile.Key} 文件夹复制到：
   {profile.Location.PgsUserRoot}\..\
   （覆盖同名文件夹；恢复后应存在 {profile.Location.PgsUserRoot}\{manifest.VersionFolder}\ContainersRoot）
3. 启动游戏，Xbox 云存档会处理后续同步。

注意
- current 是平台软链接，压缩包里只是空文件夹占位；手动恢复时请保留原目录里的 current 链接，不要用空文件夹覆盖它。
- 工具内的“恢复存档”只覆盖 ContainersRoot，并会镜像删除多余容器，保证与备份逐字节一致。
- 单槽位：再次备份会覆盖这个压缩包。
""";
}
