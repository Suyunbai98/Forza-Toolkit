using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FH6Manager.Core.Backup;

/// <summary>
/// 备份包的结构与路径校验。
/// 恢复前必须全部通过：清单字段、文件路径、哈希格式、ZIP 条目一一对应、账号/版本关联。
/// 任何一条不通过都不得写入存档。
/// </summary>
public static class BackupValidation
{
    private const int MaxErrors = 10;

    // 显式列出 Windows 非法字符，避免依赖运行平台（Path.GetInvalidFileNameChars 在非 Windows 上不同）。
    private static readonly char[] InvalidPathChars = ['<', '>', ':', '"', '|', '?', '*'];

    private const long MaxManifestTotalBytes = 64L * 1024 * 1024 * 1024;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>恢复前的完整校验：清单 + 目标关联 + ZIP 条目。</summary>
    public static IReadOnlyList<string> ValidateForRestore(
        SaveProfile profile, BackupManifest? manifest, ZipArchive zip)
    {
        if (manifest is null) return ["备份 manifest 缺失或损坏"];

        var errors = new List<string>();
        errors.AddRange(ValidateManifest(manifest));
        errors.AddRange(ValidateTarget(profile, manifest));
        errors.AddRange(ValidateZipEntries(zip, manifest));
        return Limit(errors);
    }

    /// <summary>清单结构校验：schema、键、版本目录、文件数、路径、哈希格式、重复路径、指纹。</summary>
    public static IReadOnlyList<string> ValidateManifest(BackupManifest? manifest)
    {
        if (manifest is null) return ["备份 manifest 缺失或损坏"];
        if (manifest.Files is null) return ["清单缺少文件列表"];

        var errors = new List<string>();

        if (!string.Equals(manifest.Schema, BackupService.Schema, StringComparison.Ordinal))
            errors.Add($"清单 schema 不受支持：{manifest.Schema ?? "(空)"}");
        if (!IsSafeSegment(manifest.ProfileKey))
            errors.Add($"清单 ProfileKey 非法：{manifest.ProfileKey ?? "(空)"}");
        if (!IsSafeSegment(manifest.VersionFolder))
            errors.Add($"清单 VersionFolder 非法：{manifest.VersionFolder ?? "(空)"}");
        if (manifest.FileCount != manifest.Files.Count)
            errors.Add($"清单文件数不一致：声明 {manifest.FileCount}，实际 {manifest.Files.Count}");
        if (!IsHex(manifest.Fingerprint, 32))
            errors.Add("清单指纹格式非法");

        long total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (file is null)
            {
                errors.Add("清单包含空文件项");
                continue;
            }

            if (!TryNormalizeRelativePath(file.Path, out var path, out var reason))
            {
                errors.Add($"文件路径非法（{reason}）：{file.Path}");
                continue;
            }

            if (!seen.Add(path))
                errors.Add($"文件路径重复：{path}");
            if (file.Bytes < 0 || file.Bytes > MaxManifestTotalBytes)
                errors.Add($"文件大小非法：{path}");
            else
            {
                try
                {
                    total = checked(total + file.Bytes);
                    if (total > MaxManifestTotalBytes)
                        errors.Add($"清单累计总大小超过上限：{path}");
                }
                catch (OverflowException)
                {
                    errors.Add($"清单累计总大小溢出：{path}");
                }
            }
            if (!IsHex(file.Sha256, 64))
                errors.Add($"SHA-256 格式非法：{path}");
        }

        if (manifest.TotalBytes != total)
            errors.Add($"清单总大小不一致：声明 {manifest.TotalBytes}，实际 {total}");

        if (errors.Count == 0 &&
            !string.Equals(manifest.Fingerprint, ComputeFingerprint(manifest.Files), StringComparison.OrdinalIgnoreCase))
            errors.Add("清单指纹与文件列表不一致");

        return Limit(errors);
    }

    /// <summary>恢复目标关联校验：ProfileKey、AccountId、存档格式版本。</summary>
    public static IReadOnlyList<string> ValidateTarget(SaveProfile profile, BackupManifest manifest)
    {
        var errors = new List<string>();

        if (!string.Equals(manifest.ProfileKey, profile.Key, StringComparison.OrdinalIgnoreCase))
            errors.Add($"备份属于另一个存档配置：{manifest.ProfileKey} ≠ {profile.Key}");

        if (!string.IsNullOrWhiteSpace(manifest.AccountId) &&
            !string.IsNullOrWhiteSpace(profile.AccountId) &&
            !string.Equals(manifest.AccountId, profile.AccountId, StringComparison.OrdinalIgnoreCase))
            errors.Add($"备份属于另一个账号：{manifest.AccountId} ≠ {profile.AccountId}");

        var backupVersion = manifest.SaveVersion?.Trim();
        var currentVersion = profile.Location.SaveVersion?.Trim();
        if (!string.IsNullOrEmpty(backupVersion) && !string.IsNullOrEmpty(currentVersion))
        {
            if (!string.Equals(backupVersion, currentVersion, StringComparison.OrdinalIgnoreCase))
                errors.Add($"备份的存档格式版本与当前不同：{backupVersion} ≠ {currentVersion}");
        }
        else if (!string.Equals(manifest.VersionFolder, profile.Location.VersionFolder, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"无法确认存档格式版本，且版本目录不同：{manifest.VersionFolder} ≠ {profile.Location.VersionFolder}");
        }

        return errors;
    }

    /// <summary>ZIP 条目与清单逐一对应：无重复、无未声明条目、无缺失、无大小/路径不一致。</summary>
    public static IReadOnlyList<string> ValidateZipEntries(ZipArchive zip, BackupManifest manifest)
    {
        if (manifest.Files is null) return ["清单缺少文件列表"];

        var errors = new List<string>();

        var expected = new Dictionary<string, BackupFileEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!TryNormalizeRelativePath(file.Path, out var path, out _)) continue;
            expected[BackupService.SavePrefix(manifest) + path] = file;
        }

        var keyPrefix = manifest.ProfileKey + "/";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            if (name.IndexOf('\\') >= 0)
            {
                errors.Add($"压缩包条目使用了非法分隔符：{name}");
                continue;
            }

            if (!seen.Add(name))
            {
                errors.Add($"压缩包包含重复条目：{name}");
                continue;
            }

            if (name.EndsWith('/'))
            {
                var dir = name.TrimEnd('/');
                if (!TryNormalizeRelativePath(dir, out var normalized, out var reason))
                {
                    errors.Add($"目录条目非法（{reason}）：{name}");
                    continue;
                }

                if (!string.Equals(normalized, manifest.ProfileKey, StringComparison.OrdinalIgnoreCase) &&
                    !normalized.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase))
                    errors.Add($"目录条目不在存档目录内：{name}");
                continue;
            }

            if (string.Equals(name, BackupService.ManifestEntry, StringComparison.Ordinal) ||
                string.Equals(name, BackupService.RestoreReadmeName, StringComparison.Ordinal))
                continue;

            if (expected.TryGetValue(name, out var file))
            {
                matched.Add(name);
                if (entry.Length != file.Bytes)
                    errors.Add($"条目大小与清单不一致：{name}");
                continue;
            }

            // 允许存档根目录下的平台元数据 json（单层）
            if (name.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = name[keyPrefix.Length..];
                if (!rest.Contains('/') && rest.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            errors.Add($"压缩包包含清单未声明的条目：{name}");
        }

        foreach (var name in expected.Keys)
        {
            if (!matched.Contains(name))
                errors.Add($"压缩包缺少清单声明的条目：{name}");
        }

        return Limit(errors);
    }

    /// <summary>统一分隔符后校验单个相对路径；拒绝绝对路径、空段、. / ..、非法字符与设备名。</summary>
    public static bool TryNormalizeRelativePath(string? raw, out string normalized, out string reason)
    {
        normalized = string.Empty;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
        {
            reason = "空路径";
            return false;
        }

        var value = raw.Replace('\\', '/');
        if (value.Any(char.IsControl))
        {
            reason = "包含控制字符";
            return false;
        }

        if (value.StartsWith('/'))
        {
            reason = "绝对路径";
            return false;
        }

        if (value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':')
        {
            reason = "带盘符的绝对路径";
            return false;
        }

        if (value.Contains(':'))
        {
            reason = "包含非法字符 ':'";
            return false;
        }

        var parts = value.Split('/');
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                reason = "包含空路径段";
                return false;
            }

            if (part is "." or "..")
            {
                reason = "包含 . 或 .. 路径段";
                return false;
            }

            if (part.IndexOfAny(InvalidPathChars) >= 0)
            {
                reason = "包含非法字符";
                return false;
            }

            if (part[^1] is ' ' or '.')
            {
                reason = "路径段以空格或点结尾";
                return false;
            }

            var baseName = part.Split('.')[0];
            if (ReservedNames.Contains(baseName))
            {
                reason = "使用了 Windows 保留名称";
                return false;
            }
        }

        if (parts.Length == 0)
        {
            reason = "空路径";
            return false;
        }

        normalized = string.Join('/', parts);
        return true;
    }

    /// <summary>
    /// 把清单里的相对路径解析为目标根下的绝对路径。
    /// 统一分隔符后使用 GetFullPath，并以带目录分隔符的根做边界比较（防止仅字符串前缀误判）。
    /// </summary>
    public static string ResolveTarget(string root, string relativePath)
    {
        if (!TryNormalizeRelativePath(relativePath, out var normalized, out var reason))
            throw new InvalidDataException($"备份路径非法（{reason}）：{relativePath}");

        var rootFull = Path.GetFullPath(root);
        if (!rootFull.EndsWith(Path.DirectorySeparatorChar))
            rootFull += Path.DirectorySeparatorChar;

        var target = Path.GetFullPath(
            Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));

        if (!target.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("备份路径越出目标目录：" + relativePath);

        return target;
    }

    public static string ComputeFingerprint(IEnumerable<BackupFileEntry> files)
    {
        var sb = new StringBuilder();
        foreach (var e in files.OrderBy(e => e.Path, StringComparer.Ordinal))
            sb.Append(e.Path).Append('|').Append(e.Bytes).Append('|').Append(e.Sha256).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant()[..32];
    }

    private static bool IsSafeSegment(string? value) =>
        TryNormalizeRelativePath(value, out var normalized, out _) && !normalized.Contains('/');

    private static bool IsHex(string? value, int length)
    {
        if (value is null || value.Length != length) return false;
        foreach (var ch in value)
        {
            if (!char.IsAsciiHexDigit(ch)) return false;
        }
        return true;
    }

    private static IReadOnlyList<string> Limit(List<string> errors)
    {
        if (errors.Count <= MaxErrors) return errors;
        var result = errors.Take(MaxErrors).ToList();
        result.Add($"……其余 {errors.Count - MaxErrors} 条错误已省略");
        return result;
    }
}
