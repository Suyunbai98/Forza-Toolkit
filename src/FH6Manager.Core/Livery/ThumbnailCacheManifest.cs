using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace FH6Manager.Core.Livery;

public sealed record AppliedLiveryResult(
    bool Available,
    IReadOnlySet<string> AppliedTokens,
    string? ManifestPath,
    string? Error);

/// <summary>
/// 只读解析 FH6 CacheThumbnails/.manifest（两表：物化缓存表 + 在册注册表），
/// 提取当前正喷在车库车辆上的 26 位 Crockford Base32 涂装 Token。不写文件、不扫内存。
/// </summary>
public static partial class ThumbnailCacheManifest
{
    private const uint ExpectedVersion = 2;
    // 方案记录为 v1；本机 FH6 实际 .manifest 第二表为 v2（同样的布局），两种都接受。
    private const uint MinRegistryVersion = 1;
    private const uint MaxRegistryVersion = 2;
    private const int MaxRecordCount = 1_000_000;
    private const string Crockford32 = "0123456789abcdefghjkmnpqrstvwxyz";

    [GeneratedRegex(@"^\d{3,6}_[0-9a-f]{16}(?:bm\d+|u(?<token>[0-9a-z]{26}))_bigThumb\.webp$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogicalNamePattern();

    /// <summary>将 header 末尾 16 字节编码为 26 位 Crockford Base32 涂装 Token。</summary>
    public static string EncodeLiveryToken(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.Length < 16) return string.Empty;
        var tail = headerBytes[^16..];
        Span<char> chars = stackalloc char[26];
        int acc = 0, bits = 0, pos = 0;
        foreach (var b in tail)
        {
            acc = (acc << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                chars[pos++] = Crockford32[(acc >> bits) & 0x1F];
                acc &= (1 << bits) - 1;
            }
        }

        if (bits > 0)
            chars[pos++] = Crockford32[(acc << (5 - bits)) & 0x1F];

        return new string(chars[..pos]);
    }

    /// <summary>按顺序查找默认 .manifest 位置（直装目录优先，其次 Microsoft.* 包目录）。</summary>
    public static string? FindManifestPath()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) return null;

            var direct = Path.Combine(local, "ForzaHorizon6", "LocalStorage_Cache", "CacheThumbnails", ".manifest");
            if (File.Exists(direct)) return direct;

            var packages = Path.Combine(local, "Packages");
            if (!Directory.Exists(packages)) return null;
            foreach (var dir in Directory.EnumerateDirectories(packages, "Microsoft.*"))
            {
                var candidate = Path.Combine(dir, "LocalCache", "Local", "LocalStorage_Cache", "CacheThumbnails", ".manifest");
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (Exception)
        {
            // 探测失败按不可用处理（三态 null，绝不误判为“未喷涂”）
        }

        return null;
    }

    /// <summary>读取 .manifest 并解析已喷涂 Token；任何异常都降级为 Available=false。</summary>
    public static AppliedLiveryResult LoadApplied(string? manifestPath = null)
    {
        var path = manifestPath ?? FindManifestPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new AppliedLiveryResult(false, new HashSet<string>(), path, ".manifest 不存在");

        try
        {
            return ParseAppliedTokens(File.ReadAllBytes(path), path);
        }
        catch (Exception ex)
        {
            return new AppliedLiveryResult(false, new HashSet<string>(), path, ex.Message);
        }
    }

    /// <summary>只读解析 .manifest 第二表，提取当前正喷在车上的全部 26 位涂装 Token。</summary>
    public static AppliedLiveryResult ParseAppliedTokens(ReadOnlySpan<byte> data, string? manifestPath = null)
    {
        if (data.Length < 8)
            return new(false, new HashSet<string>(), manifestPath, "manifest 文件过短");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        if (version != ExpectedVersion || count > MaxRecordCount)
            return new(false, new HashSet<string>(), manifestPath,
                $"不支持的 manifest 版本或记录数异常（v{version}, count={count}）");

        var offset = 8;
        // 顺序跳过第一表（GUID/物化表）：u32 nameLen + UTF-8 name + 16B GUID
        for (uint i = 0; i < count; i++)
        {
            if (offset + 4 > data.Length)
                return new(false, new HashSet<string>(), manifestPath, "第一表不完整");
            var nameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            offset += 4;
            if (nameLen <= 0 || nameLen > 4096 || offset + nameLen + 16 > data.Length)
                return new(false, new HashSet<string>(), manifestPath, "第一表条目越界");
            offset += nameLen + 16;
        }

        // 解析第二表（在册注册表）
        if (offset + 16 > data.Length)
            return new(false, new HashSet<string>(), manifestPath, "缺少第二表注册表");

        var regVersion = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        var regCount = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 12)..]);
        if (regVersion < MinRegistryVersion || regVersion > MaxRegistryVersion || regCount > MaxRecordCount)
            return new(false, new HashSet<string>(), manifestPath, $"不支持的注册表版本（v{regVersion}）");

        offset += 16;
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint i = 0; i < regCount; i++)
        {
            if (offset + 4 > data.Length)
                return new(false, new HashSet<string>(), manifestPath, "第二表不完整");
            var nameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            offset += 4;
            if (nameLen <= 0 || nameLen > 4096 || offset + nameLen > data.Length)
                return new(false, new HashSet<string>(), manifestPath, "第二表条目越界");

            var logicalName = Encoding.UTF8.GetString(data.Slice(offset, nameLen));
            offset += nameLen;
            var m = LogicalNamePattern().Match(logicalName);
            if (m.Success && m.Groups["token"].Success)
                tokens.Add(m.Groups["token"].Value.ToLowerInvariant());
        }

        return tokens.Count > 0
            ? new(true, tokens, manifestPath, null)
            : new(false, tokens, manifestPath, "注册表未包含有效涂装条目");
    }
}
