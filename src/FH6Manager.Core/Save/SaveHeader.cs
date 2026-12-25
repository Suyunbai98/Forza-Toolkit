using System.Buffers.Binary;
using System.Text;
using FH6Manager.Core.Livery;

namespace FH6Manager.Core.Save;

/// <summary>
/// 容器内 <c>header</c> 文件的解析结果（实测格式，best-effort）：
///   u32 format(=7) | u32 nameChars | UTF-16LE name | u32 descChars | UTF-16LE desc? | 8 x u16 时间戳
///   | u32 x | 6B hash | u16 marker(=9) | u32 authorChars | UTF-16LE author | ... | 16B guid?
/// 解析失败时保留 <see cref="Raw"/>，不影响调用方。
/// </summary>
public sealed record SaveHeader(
    uint Format,
    string? DisplayName,
    string? Description,
    string? Author,
    DateTimeOffset? CreatedAt,
    string? Guid,
    byte[] Raw,
    int ParsedBytes,
    string? ParseError)
{
    public int LeftoverBytes => Raw.Length - ParsedBytes;
    public bool IsParsed => ParseError is null && DisplayName is not null;

    /// <summary>header 末尾 16 字节换算出的 26 位涂装 Token（用于 .manifest 已喷涂检测）。</summary>
    public string LiveryToken => ThumbnailCacheManifest.EncodeLiveryToken(Raw);

    public static SaveHeader Parse(ReadOnlySpan<byte> data)
    {
        var raw = data.ToArray();
        try
        {
            var offset = 0;
            var format = ReadU32(data, ref offset);
            if (format is 0 or > 64) throw new FormatException($"unexpected format {format}");

            var nameCharsRaw = ReadU32(data, ref offset);
            if (nameCharsRaw > 512u) throw new FormatException("header string length out of bounds");
            var name = ReadUtf16(data, ref offset, (int)nameCharsRaw);

            // 名称之后是可选描述：u32 字符数（0 = 无），随后 UTF-16LE
            var descCharsRaw = ReadU32(data, ref offset);
            if (descCharsRaw > 2048u) throw new FormatException("header string length out of bounds");
            var descChars = (int)descCharsRaw;
            string? description = null;
            if (descChars > 0)
            {
                description = ReadUtf16(data, ref offset, descChars);
                if (description.Any(ch => ch < ' ' && ch != '\t')) description = null;
            }

            // 实测：8 个 u16 = 年,月,未知(星期?),日,时,分,秒,毫秒
            var stamp = new ushort[8];
            for (var i = 0; i < stamp.Length; i++) stamp[i] = ReadU16(data, ref offset);

            int year = stamp[0], month = stamp[1], day = stamp[3];
            int hour = stamp[4], minute = stamp[5], second = stamp[6];

            DateTimeOffset? created = null;
            if (year is >= 2000 and <= 2100 && month is >= 1 and <= 12 && day is >= 1 and <= 31 &&
                hour < 24 && minute < 60 && second < 60)
            {
                try { created = new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.FromHours(8)); }
                catch (ArgumentOutOfRangeException) { /* 非法日期保持 null */ }
            }

            var x = ReadU32(data, ref offset);
            _ = x;

            offset += 6; // 6 字节摘要/盐
            // 实测该 u16 不是常量（调校=0x0009，玩家涂装=任意值），不能用来校验
            var tag = ReadU16(data, ref offset);
            _ = tag;

            var authorCharsRaw = ReadU32(data, ref offset);
            if (authorCharsRaw > 256u) throw new FormatException("header string length out of bounds");
            var author = authorCharsRaw > 0 ? ReadUtf16(data, ref offset, (int)authorCharsRaw) : null;

            string? guid = null;
            if (TrySliceAnchoredGuid(raw, offset, out var anchoredGuid))
                guid = new System.Guid(anchoredGuid).ToString("D").ToUpperInvariant();
            else if (raw.Length - offset >= 16 && ThumbnailCacheManifest.TrySliceContentGuid(raw, out var guidSpan))
                guid = new System.Guid(guidSpan).ToString("D").ToUpperInvariant();

            return new SaveHeader(format, name, description, author, created, guid, raw, offset, null);
        }
        catch (Exception ex)
        {
            return new SaveHeader(0, null, null, null, null, null, raw, 0, ex.Message);
        }
    }

    /// <summary>
    /// 在 author 之后扫描 01 02 00..00 (9B) + u32 layerCount + u32 carId 结构锚点并提取紧随的 16B 内容 GUID，
    /// 兼容 0/2/12/14 字节等可变尾部。
    /// </summary>
    private static bool TrySliceAnchoredGuid(ReadOnlySpan<byte> raw, int afterAuthorOffset, out ReadOnlySpan<byte> guidSpan)
    {
        var start = Math.Clamp(afterAuthorOffset, 0, raw.Length);
        for (var p = start; p + 33 <= raw.Length; p++)
        {
            if (raw[p] != 0x01 || raw[p + 1] != 0x02) continue;
            if (raw.Slice(p + 2, 7).IndexOfAnyExcept((byte)0) >= 0) continue;

            var carId = BinaryPrimitives.ReadUInt32LittleEndian(raw[(p + 13)..]);
            if (carId is 0 or >= 100_000) continue;

            var candidate = raw.Slice(p + 17, 16);
            if (candidate.IndexOfAnyExcept((byte)0) >= 0)
            {
                guidSpan = candidate;
                return true;
            }
        }

        guidSpan = default;
        return false;
    }

    private static uint ReadU32(ReadOnlySpan<byte> data, ref int offset)
    {
        var v = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        offset += 4;
        return v;
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, ref int offset)
    {
        var v = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
        offset += 2;
        return v;
    }

    private static string ReadUtf16(ReadOnlySpan<byte> data, ref int offset, int chars)
    {
        var bytes = chars * 2;
        if (offset + bytes > data.Length) throw new FormatException("string out of range");
        var s = Encoding.Unicode.GetString(data.Slice(offset, bytes)).TrimEnd('\0');
        offset += bytes;
        return s;
    }
}
