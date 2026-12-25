using System.Buffers.Binary;

namespace FH6Manager.Core.Livery;

/// <summary>
/// 从解压后的 vlrc 载荷统计涂装层数：
/// 在 gyvl 体节之后找到 yrvl 统计表，各截面计数之和即层数（最多 11 个截面）。
/// 拍卖/空壳涂装的 C_livery 可能全是 0，此时返回 0。
/// </summary>
public static class LiveryLayers
{
    private static ReadOnlySpan<byte> Gyvl => "gyvl"u8;
    private static ReadOnlySpan<byte> Yrvl => "yrvl"u8;

    public static int? TryCount(ReadOnlySpan<byte> payload)
    {
        try
        {
            var gyvl = IndexOf(payload, Gyvl, 0);
            if (gyvl < 4) return null;

            var artworkSize = BinaryPrimitives.ReadUInt32LittleEndian(payload[(gyvl - 4)..]);
            var stats = -1;

            var artworkEnd = (long)gyvl + artworkSize;
            if (artworkEnd + 4 <= payload.Length &&
                payload.Slice((int)artworkEnd, 4).SequenceEqual(Yrvl))
            {
                stats = (int)artworkEnd;
            }

            if (stats < 0)
                stats = IndexOf(payload, Yrvl, gyvl + 4);

            if (stats < 0) return null;

            var paint = IndexOf(payload, Yrvl, stats + 4);
            if (paint < 0) return null;

            var count = Math.Min(11, (paint - stats - 4) / 4);
            if (count <= 0) return null;

            long total = 0;
            for (var i = 0; i < count; i++)
            {
                var section = BinaryPrimitives.ReadUInt32LittleEndian(payload[(stats + 4 + i * 4)..]);
                if (section > 50_000) return null;
                total += section;
                if (total > 200_000) return null;
            }

            return (int)total;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int IndexOf(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle, int start)
    {
        if (start < 0) start = 0;
        if (needle.Length == 0 || start >= haystack.Length) return -1;

        var window = haystack[start..];
        var index = window.IndexOf(needle);
        return index < 0 ? -1 : start + index;
    }
}
