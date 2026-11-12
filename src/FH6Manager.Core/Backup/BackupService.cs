using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace FH6Manager.Core.Backup;

/// <summary>
/// 单槽位备份：每个存档配置只保留最近一次备份，新备份通过“暂存 → 全量校验 → 原子替换”覆盖旧备份。
/// 旧备份在新备份校验通过前不会删除；备份失败时保持原样。
/// </summary>
public sealed class BackupService
{
    public const string Schema = "fh6.backup/1";
    public const string RestoreReadmeName = "README-恢复说明.txt";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public BackupService(string? root = null) => Root = root ?? DefaultRoot;

    public string Root { get; }

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FH6Manager", "Backups");

    public string DirectoryFor(string profileKey) => Path.Combine(Root, Sanitize(profileKey));
    public string FilesDirectoryFor(string profileKey) => Path.Combine(DirectoryFor(profileKey), "files");

    public BackupSummary? Get(string profileKey)
    {
        var dir = DirectoryFor(profileKey);
        var manifestPath = Path.Combine(dir, "manifest.json");
        if (!File.Exists(manifestPath)) return null;

        try
        {
            var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath), Json);
            return manifest is null ? null : new BackupSummary(profileKey, dir, manifest, true);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public BackupSummary Create(SaveProfile profile, Action<string>? progress = null)
    {
        var dest = DirectoryFor(profile.Key);
        var staging = dest + ".new-" + Guid.NewGuid().ToString("N")[..8];
        var stagingFiles = Path.Combine(staging, "files");

        Directory.CreateDirectory(stagingFiles);

        try
        {
            var entries = new List<BackupFileEntry>();
            long total = 0;
            var n = 0;

            foreach (var file in EnumerateRelativeFiles(profile.Location.ContainersRoot))
            {
                var source = Path.Combine(profile.Location.ContainersRoot, file);
                var target = Path.Combine(stagingFiles, file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);

                var hash = HashFile(target);
                entries.Add(new BackupFileEntry(file.Replace('\\', '/'), new FileInfo(target).Length, hash));
                total += new FileInfo(target).Length;
                if (++n % 25 == 0) progress?.Invoke($"复制 {n} 个文件…");
            }

            CopyPlatformMetadata(profile.Location.PgsUserRoot, staging);

            var fingerprint = Fingerprint(entries);
            var manifest = new BackupManifest(
                Schema,
                profile.Key,
                profile.AccountId,
                profile.Location.SaveVersion,
                profile.Location.VersionFolder,
                entries.Count,
                total,
                DateTimeOffset.Now,
                fingerprint,
                entries);

            File.WriteAllText(Path.Combine(staging, "manifest.json"),
                JsonSerializer.Serialize(manifest, Json), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(staging, RestoreReadmeName),
                BuildRestoreReadme(profile, manifest), new UTF8Encoding(false));

            // 校验通过才替换旧备份
            progress?.Invoke("校验新备份…");
            var verification = VerifyDirectory(stagingFiles, manifest);
            if (!verification.Ok)
                throw new InvalidDataException($"新备份校验失败：{verification}");

            if (Directory.Exists(dest))
            {
                var old = dest + ".old-" + Guid.NewGuid().ToString("N")[..8];
                Directory.Move(dest, old);
                try
                {
                    Directory.Move(staging, dest);
                }
                catch
                {
                    Directory.Move(old, dest);
                    throw;
                }

                try { Directory.Delete(old, recursive: true); } catch { /* 旧备份清理失败不影响结果 */ }
            }
            else
            {
                Directory.CreateDirectory(Root);
                Directory.Move(staging, dest);
            }

            // 主备份成功后，上一次恢复留下的“恢复前快照”已冗余，清掉省空间
            if (!profile.Key.EndsWith(".prerestore", StringComparison.OrdinalIgnoreCase))
            {
                var stale = DirectoryFor(profile.Key + ".prerestore");
                if (Directory.Exists(stale))
                {
                    try { Directory.Delete(stale, recursive: true); } catch { /* 忽略 */ }
                }
            }

            progress?.Invoke($"完成：{entries.Count} 个文件 / {total / 1024.0 / 1024:0.0} MB");
            return new BackupSummary(profile.Key, dest, manifest, true);
        }
        catch
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
            throw;
        }
    }

    public BackupVerification Verify(string profileKey)
    {
        var summary = Get(profileKey);
        if (summary is null) return new BackupVerification(false, 0, 0, 0, ["备份不存在或 manifest 损坏"]);

        return VerifyDirectory(FilesDirectoryFor(profileKey), summary.Manifest);
    }

    /// <summary>把备份镜像写回存档目录；写之前自动把当前状态快照到 &lt;key&gt;.prerestore。</summary>
    public RestoreResult Restore(SaveProfile profile, Action<string>? progress = null)
    {
        if (profile.GameRunning)
            throw new InvalidOperationException("游戏正在运行，已阻止恢复。请先退出游戏。");

        var summary = Get(profile.Key) ?? throw new InvalidOperationException("没有可用的备份");
        var verification = Verify(profile.Key);
        if (!verification.Ok) throw new InvalidDataException($"备份校验失败：{verification}");

        // 恢复前快照当前状态（单槽位覆盖，避免磁盘翻倍）
        progress?.Invoke("保存当前状态快照…");
        var safetyKey = profile.Key + ".prerestore";
        Create(new SaveProfile
        {
            Key = safetyKey,
            AccountId = profile.AccountId,
            DisplayName = "恢复前自动快照",
            Location = profile.Location,
            ContainerCount = profile.ContainerCount,
            TotalBytes = profile.TotalBytes,
            LastModified = profile.LastModified,
            GameRunning = false,
        }, progress);

        var source = FilesDirectoryFor(profile.Key);
        var target = profile.Location.ContainersRoot;

        var wanted = summary.Manifest.Files.Select(f => f.Path.Replace('/', '\\'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var copied = 0;
        foreach (var file in summary.Manifest.Files)
        {
            var relative = file.Path.Replace('/', '\\');
            var from = Path.Combine(source, relative);
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true);
            copied++;
        }

        // 镜像恢复：删除备份里没有的文件/目录
        var deleted = 0;
        foreach (var file in EnumerateRelativeFiles(target).ToList())
        {
            if (wanted.Contains(file)) continue;
            File.Delete(Path.Combine(target, file));
            deleted++;
        }

        RemoveEmptyDirectories(target);

        progress?.Invoke("校验恢复结果…");
        var restored = VerifyDirectory(target, summary.Manifest);
        if (!restored.Ok) throw new InvalidDataException($"恢复后校验失败：{restored}");

        return new RestoreResult(copied, deleted, restored.Checked,
            DirectoryFor(safetyKey));
    }

    private static BackupVerification VerifyDirectory(string root, BackupManifest manifest)
    {
        var missing = 0;
        var mismatched = 0;
        var errors = new List<string>();

        foreach (var entry in manifest.Files)
        {
            var path = Path.Combine(root, entry.Path.Replace('/', '\\'));
            if (!File.Exists(path))
            {
                missing++;
                if (errors.Count < 10) errors.Add("缺失: " + entry.Path);
                continue;
            }

            try
            {
                if (!string.Equals(HashFile(path), entry.Sha256, StringComparison.OrdinalIgnoreCase))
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

    private static IEnumerable<string> EnumerateRelativeFiles(string root)
    {
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            yield return Path.GetRelativePath(root, file);
    }

    private static void CopyPlatformMetadata(string pgsRoot, string staging)
    {
        try
        {
            var platform = Path.Combine(staging, "platform");
            foreach (var file in Directory.EnumerateFiles(pgsRoot, "*.json", SearchOption.TopDirectoryOnly))
            {
                Directory.CreateDirectory(platform);
                File.Copy(file, Path.Combine(platform, Path.GetFileName(file)), overwrite: true);
            }
        }
        catch (Exception)
        {
            // 平台元数据只是诊断副本，失败不影响备份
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

    private static string Fingerprint(List<BackupFileEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries.OrderBy(e => e.Path, StringComparer.Ordinal))
            sb.Append(e.Path).Append('|').Append(e.Bytes).Append('|').Append(e.Sha256).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant()[..32];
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
FH6 Manager 备份 — 手工恢复说明
==============================

存档配置 : {profile.Key}
账号     : {profile.AccountId}
存档版本 : v{manifest.VersionFolder}
SaveVersion: {manifest.SaveVersion}
备份时间 : {manifest.CreatedAt:yyyy-MM-dd HH:mm:ss}
文件数量 : {manifest.FileCount}
总大小   : {manifest.TotalBytes / 1024.0 / 1024:0.0} MB
指纹     : {manifest.Fingerprint}

手动恢复步骤（不依赖本工具）
1. 完全退出游戏，并退出 Xbox 应用（避免云同步覆盖）。
2. 打开存档目录：
   {profile.Location.ContainersRoot}
3. 把本备份 files 目录下的所有内容复制进去，覆盖同名文件。
4. 确认本机与云端状态：建议先断开网络，启动一次游戏确认存档正常，再联网。
5. 如果游戏提示存档损坏或云端版本更新，请用 Xbox 应用恢复云端版本。

注意
- 本备份为“单槽位”备份：同一存档再次备份会覆盖它（写入前会完整校验）。
- 平台元数据（*.json）保存在 platform 目录，仅作诊断参考，恢复时不需要复制。
""";
}
