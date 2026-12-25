using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FH6Manager.Core.IO;

namespace FH6Manager.Core.Livery;

public sealed record AppliedLiveryResult(
    bool Available,
    IReadOnlySet<string> AppliedTokens,
    string? ManifestPath,
    string? Error);

/// <summary>
/// 只读解析 FH6 CacheThumbnails/.manifest（第一表物化缓存表 + 第二表多账号分桶在册注册表），
/// 提取当前正喷在车库车辆上的 26 位 Crockford Base32 涂装 Token。不写文件、不扫内存。
/// </summary>
public static partial class ThumbnailCacheManifest
{
    private const uint ExpectedVersion = 2;
    private const uint MaxBucketCount = 64;
    private const int MaxRecordCount = 1_000_000;
    private const string Crockford32 = "0123456789abcdefghjkmnpqrstvwxyz";

    [GeneratedRegex(@"^\d{3,6}_[0-9a-f]{16}(?:bm\d+|u(?<token>[0-9a-z]{26}))_bigThumb\.webp$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogicalNamePattern();

    /// <summary>将 16 字节 GUID 编码为 26 位 Crockford Base32 涂装 Token（全零返回空串）。</summary>
    public static string EncodeGuid16(ReadOnlySpan<byte> guid16)
    {
        if (guid16.Length != 16 || guid16.IndexOfAnyExcept((byte)0) < 0)
            return string.Empty;

        Span<char> chars = stackalloc char[26];
        int acc = 0, bits = 0, pos = 0;
        foreach (var b in guid16)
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

    /// <summary>将 header 中的 16 字节内容 GUID 编码为 26 位 Crockford Base32 涂装 Token。</summary>
    public static string EncodeLiveryToken(ReadOnlySpan<byte> headerBytes) =>
        TrySliceContentGuid(headerBytes, out var guidBytes)
            ? EncodeGuid16(guidBytes)
            : string.Empty;

    /// <summary>
    /// 从 header 中提取全部候选 26 位涂装 Token（同时覆盖分享 GUID #1 与本地内容 GUID #2）。
    /// 通过 author 之后的正向锚点（01 02 ... u32 carId）定位，免疫尾部 0/2/12/14 字节长度变化。
    /// </summary>
    public static IReadOnlyList<string> ExtractLiveryTokens(
        ReadOnlySpan<byte> headerBytes, int afterAuthorOffset, int carId)
    {
        var result = new List<string>(2);
        void TryAdd(ReadOnlySpan<byte> slice)
        {
            var tok = EncodeGuid16(slice);
            if (tok.Length > 0 && !result.Contains(tok, StringComparer.OrdinalIgnoreCase))
                result.Add(tok);
        }

        var start = Math.Clamp(afterAuthorOffset, 0, headerBytes.Length);
        if (carId > 0 && headerBytes.Length >= start + 17)
        {
            for (var p = start; p + 17 <= headerBytes.Length; p++)
            {
                if (headerBytes[p] != 0x01 || headerBytes[p + 1] != 0x02) continue;
                var carPos = p + 13;
                if (BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[carPos..]) != (uint)carId) continue;

                // GUID #2: 紧跟 u32 carId 后 16 字节（无视尾部 0/2/12/14 字节填充）
                if (carPos + 20 <= headerBytes.Length)
                    TryAdd(headerBytes.Slice(carPos + 4, 16));

                // GUID #1: 紧贴 01 02 标记前 16 字节（即 carPos-29..carPos-13，已分享涂装距末尾 49 字节）
                if (p - 16 >= start)
                    TryAdd(headerBytes.Slice(p - 16, 16));

                break;
            }
        }

        // 兜底：若旧格式未命中锚点，兼容末尾 14 字节补零与常规末尾 16 字节
        if (result.Count == 0 && TrySliceContentGuid(headerBytes, out var fallbackGuid))
            TryAdd(fallbackGuid);

        return result;
    }

    /// <summary>
    /// 提取 header 内的 16 字节内容 GUID：
    /// 若尾部存在 14 字节全 0 填充且 [^30..^14] 非全 0，则取 [^30..^14]；
    /// 否则取非全 0 的末尾 16 字节；全 0 或长度不足返回 false。
    /// </summary>
    public static bool TrySliceContentGuid(ReadOnlySpan<byte> headerBytes, out ReadOnlySpan<byte> guidBytes)
    {
        if (headerBytes.Length >= 30 && headerBytes[^14..].IndexOfAnyExcept((byte)0) < 0)
        {
            var shifted = headerBytes[^30..^14];
            if (shifted.IndexOfAnyExcept((byte)0) >= 0)
            {
                guidBytes = shifted;
                return true;
            }
        }

        if (headerBytes.Length >= 16)
        {
            var tail = headerBytes[^16..];
            if (tail.IndexOfAnyExcept((byte)0) >= 0)
            {
                guidBytes = tail;
                return true;
            }
        }

        guidBytes = default;
        return false;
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

    /// <summary>读取 .manifest 并解析已喷涂 Token（共享读写锁 + 64 MB 限流）；任何异常都降级为 Available=false。</summary>
    public static AppliedLiveryResult LoadApplied(string? manifestPath = null, string? accountId = null)
    {
        const long MaxManifestBytes = 64L * 1024 * 1024;
        var path = manifestPath ?? FindManifestPath();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new AppliedLiveryResult(false, new HashSet<string>(), path, ".manifest 不存在");

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length <= 0 || fs.Length > MaxManifestBytes)
                return new AppliedLiveryResult(false, new HashSet<string>(), path, ".manifest 大小超出预期范围");

            var bytes = BoundedStreamCopier.ReadAll(fs, MaxManifestBytes, ".manifest", leaveOpen: true);
            return ParseAppliedTokens(bytes, path, accountId);
        }
        catch (Exception ex)
        {
            return new AppliedLiveryResult(false, new HashSet<string>(), path, ex.Message);
        }
    }

    private static List<ulong> ParseTargetXuids(string? accountId)
    {
        var candidates = new List<ulong>(2);
        if (string.IsNullOrWhiteSpace(accountId)) return candidates;
        var s = accountId.Trim();
        if (s.Equals("manual", StringComparison.OrdinalIgnoreCase)) return candidates;

        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexOnly))
                candidates.Add(hexOnly);
            return candidates;
        }

        if (ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec))
            candidates.Add(dec);
        if (ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) &&
            !candidates.Contains(hex))
            candidates.Add(hex);

        return candidates;
    }

    /// <summary>只读解析 .manifest 第二表，提取当前正喷在车上的全部 26 位涂装 Token（支持按账号 XUID 隔离分桶）。</summary>
    public static AppliedLiveryResult ParseAppliedTokens(
        ReadOnlySpan<byte> data, string? manifestPath = null, string? accountId = null)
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
            if (data.Length - offset < 4)
                return new(false, new HashSet<string>(), manifestPath, "第一表不完整");
            var nameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            offset += 4;
            if (nameLen <= 0 || nameLen > 4096 || data.Length - offset < nameLen + 16)
                return new(false, new HashSet<string>(), manifestPath, "第一表条目越界");
            offset += nameLen + 16;
        }

        // 解析第二表（在册注册表，多账号分桶）：u32 userBucketCount + N × (u64 XUID + u32 entryCount + entryCount 条逻辑名)
        if (data.Length - offset < 4)
            return new(false, new HashSet<string>(), manifestPath, "缺少第二表注册表");

        var bucketCount = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        if (bucketCount == 0 || bucketCount > MaxBucketCount)
            return new(false, new HashSet<string>(), manifestPath, $"注册表分桶数异常（{bucketCount}）");

        offset += 4;
        var allTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allMatched = 0;
        var targetXuids = ParseTargetXuids(accountId);
        var filteredTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var filteredMatched = 0;
        var matchedTargetBucket = false;

        for (uint b = 0; b < bucketCount; b++)
        {
            if (data.Length - offset < 12)
                return new(false, new HashSet<string>(), manifestPath, "第二表分桶头不完整");

            var bucketXuid = BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
            var regCount = BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 8)..]);
            if (regCount > MaxRecordCount)
                return new(false, new HashSet<string>(), manifestPath, $"注册表记录数异常（{regCount}）");

            offset += 12;
            var isTargetBucket = targetXuids.Count > 0 && targetXuids.Contains(bucketXuid);
            if (isTargetBucket) matchedTargetBucket = true;

            for (uint i = 0; i < regCount; i++)
            {
                if (data.Length - offset < 4)
                    return new(false, new HashSet<string>(), manifestPath, "第二表不完整");
                var nameLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
                offset += 4;
                if (nameLen <= 0 || nameLen > 4096 || data.Length - offset < nameLen)
                    return new(false, new HashSet<string>(), manifestPath, "第二表条目越界");

                var logicalName = Encoding.UTF8.GetString(data.Slice(offset, nameLen));
                offset += nameLen;
                var m = LogicalNamePattern().Match(logicalName);
                if (!m.Success) continue;

                allMatched++;
                if (isTargetBucket) filteredMatched++;

                if (m.Groups["token"].Success)
                {
                    var tok = m.Groups["token"].Value.ToLowerInvariant();
                    allTokens.Add(tok);
                    if (isTargetBucket) filteredTokens.Add(tok);
                }
            }
        }

        // 多分桶且成功匹配目标账号 XUID 时仅返回该分桶结果；单分桶或无法解析账号时回退合并全部。
        var useFiltered = bucketCount > 1 && matchedTargetBucket;
        var tokens = useFiltered ? filteredTokens : allTokens;
        var matchedLogicalNames = useFiltered ? filteredMatched : allMatched;

        return matchedLogicalNames > 0
            ? new(true, tokens, manifestPath, null)
            : new(false, tokens, manifestPath, "注册表未包含有效涂装条目");
    }
}
