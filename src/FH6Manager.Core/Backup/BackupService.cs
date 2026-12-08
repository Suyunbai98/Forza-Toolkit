using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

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

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public BackupService(string? root = null) => Root = root ?? DefaultRoot;

    public string Root { get; }

    public static string DefaultRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("FH6_BACKUP_ROOT");
            if (!string.IsNullOrWhiteSpace(custom)) return custom;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FH6Manager", "Backups");
        }
    }

    public string ArchivePath(string profileKey) => Path.Combine(Root, Sanitize(profileKey) + ".zip");

    public BackupSummary? Get(string profileKey)
    {
        var path = ArchivePath(profileKey);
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

    public BackupSummary Create(SaveProfile profile, Action<string>? progress = null)
    {
        Directory.CreateDirectory(Root);
        var destination = ArchivePath(profile.Key);
        var temp = destination + ".tmp-" + Guid.NewGuid().ToString("N")[..8];

        try
        {
            var files = EnumerateRelativeFiles(profile.Location.ContainersRoot)
                .Select(rel => (Relative: rel, Full: Path.Combine(profile.Location.ContainersRoot, rel)))
                .ToList();

            // 第一遍：计算哈希
            var entries = new List<BackupFileEntry>(files.Count);
            long total = 0;
            var n = 0;
            foreach (var (relative, full) in files)
            {
                var length = new FileInfo(full).Length;
                entries.Add(new BackupFileEntry(relative.Replace('\\', '/'), length, HashFile(full)));
                total += length;
                if (++n % 50 == 0) progress?.Invoke($"校验 {n}/{files.Count} 个文件…");
            }

            var manifest = new BackupManifest(
                Schema, profile.Key, profile.AccountId, profile.Location.SaveVersion,
                profile.Location.VersionFolder, entries.Count, total, DateTimeOffset.Now,
                BackupValidation.ComputeFingerprint(entries), entries);

            // 第二遍：写压缩包（目录结构 = <存档名>/<版本号>/ContainersRoot/...）
            var entryPrefix = $"{profile.Key}/{profile.Location.VersionFolder}/{SaveFolder}/";

            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                WriteEntry(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
                WriteEntry(zip, RestoreReadmeName, Encoding.UTF8.GetBytes(BuildRestoreReadme(profile, manifest)));

                var written = 0;
                foreach (var (relative, full) in files)
                {
                    var entry = zip.CreateEntry(entryPrefix + relative.Replace('\\', '/'), CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    using var fileStream = File.OpenRead(full);
                    fileStream.CopyTo(entryStream);
                    if (++written % 50 == 0) progress?.Invoke($"打包 {written}/{files.Count} 个文件…");
                }

                WriteDirectoryEntries(zip, profile, files);
                CopyTopLevelJson(profile, zip);
            }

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
        var path = ArchivePath(profileKey);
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
    /// 把压缩包解到存档目录（镜像：多余文件会被删除），恢复后逐文件哈希比对，
    /// 只有与备份逐字节一致才算成功。
    /// </summary>
    public RestoreResult Restore(SaveProfile profile, Action<string>? progress = null)
    {
        if (profile.GameRunning)
            throw new InvalidOperationException("游戏正在运行，已阻止恢复。请先退出游戏。");

        var archive = ArchivePath(profile.Key);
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

        // 恢复前快照当前状态
        progress?.Invoke("保存当前状态快照…");
        Create(profile with { Key = profile.Key + ".prerestore" }, progress);

        var target = profile.Location.ContainersRoot;
        Directory.CreateDirectory(target);

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest.Files)
        {
            if (!BackupValidation.TryNormalizeRelativePath(entry.Path, out var normalized, out _))
                throw new InvalidDataException("备份路径非法：" + entry.Path);
            wanted.Add(normalized.Replace('/', '\\'));
        }

        var copied = 0;
        using (var zip = ZipFile.OpenRead(archive))
        {
            foreach (var entry in manifest.Files)
            {
                BackupValidation.TryNormalizeRelativePath(entry.Path, out var normalized, out _);
                var zipEntry = zip.GetEntry(SavePrefix(manifest) + normalized)
                               ?? throw new InvalidDataException("备份缺少条目: " + entry.Path);
                var to = BackupValidation.ResolveTarget(target, normalized);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                zipEntry.ExtractToFile(to, overwrite: true);
                copied++;
            }
        }

        var deleted = 0;
        foreach (var file in EnumerateRelativeFiles(target).ToList())
        {
            if (wanted.Contains(file)) continue;
            File.Delete(Path.Combine(target, file));
            deleted++;
        }

        RemoveEmptyDirectories(target);

        progress?.Invoke("比对恢复结果…");
        var mismatched = 0;
        foreach (var entry in manifest.Files)
        {
            BackupValidation.TryNormalizeRelativePath(entry.Path, out var normalized, out _);
            var path = BackupValidation.ResolveTarget(target, normalized);
            if (!File.Exists(path) || !string.Equals(HashFile(path), entry.Sha256, StringComparison.OrdinalIgnoreCase))
                mismatched++;
        }

        if (mismatched > 0)
            throw new InvalidDataException($"恢复后有 {mismatched} 个文件与备份不一致");

        return new RestoreResult(copied, deleted, manifest.Files.Count, ArchivePath(profile.Key + ".prerestore"));
    }

    /// <summary>把备份压缩包复制到指定目录（网盘/移动硬盘）。</summary>
    public string Export(string profileKey, string destinationFile)
    {
        var source = ArchivePath(profileKey);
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
                var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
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

    private static BackupManifest? ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestEntry);
        if (entry is null) return null;
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return JsonSerializer.Deserialize<BackupManifest>(buffer.ToArray(), Json);
    }

    private static byte[]? ReadManifestBytes(string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        var entry = zip.GetEntry(ManifestEntry);
        if (entry is null) return null;
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static IEnumerable<string> EnumerateRelativeFiles(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            yield return Path.GetRelativePath(root, file);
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

    private static void CopyTopLevelJson(SaveProfile profile, ZipArchive zip)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(profile.Location.PgsUserRoot, "*.json", SearchOption.TopDirectoryOnly))
            {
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
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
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
