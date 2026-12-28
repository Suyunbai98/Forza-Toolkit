using System.Buffers.Binary;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace FH6Manager.Core.Thumbnails;

public sealed record DecodedTexture(int Width, int Height, byte[] Bgra);

/// <summary>
/// Forza "Grub" 纹理（游戏内 UI 缩略图的一种容器）。
/// 结构：burG 头 + 1 个 TXCB blob（像素数据）+ 1 条 TXCH 元数据（纹理头，PC 版）。
/// 大多数缩略图是 BC7；也支持 BC1-BC6 与部分未压缩格式。
/// </summary>
public static class BurGTexture
{
    private static ReadOnlySpan<byte> MagiCBurG => "burG"u8;
    private static ReadOnlySpan<byte> MagicTxcbReversed => "BCXT"u8;
    private static ReadOnlySpan<byte> MagicTxchReversed => "HCXT"u8;

    public const int DefaultMaxEdge = 4096;
    public const long DefaultMaxPixels = 16_777_216; // 16 MP

    public static bool IsBurG(ReadOnlySpan<byte> data) =>
        data.Length >= 20 && data[..4].SequenceEqual(MagiCBurG);

    public static bool TryDecode(
        ReadOnlySpan<byte> data,
        out DecodedTexture? texture,
        out string? error,
        int maxEdge = DefaultMaxEdge,
        long maxPixels = DefaultMaxPixels)
    {
        texture = null;
        error = null;

        try
        {
            if (!IsBurG(data)) throw new FormatException("not a burG texture");
            if (data.Length < 44) throw new FormatException("file too short");

            var dataLen = (ulong)data.Length;
            var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
            var totalSize = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
            var blobCount = BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
            if (blobCount != 1) throw new FormatException($"unexpected blob count {blobCount}");
            if (totalSize > dataLen) throw new FormatException("truncated file");

            var blobTag = data.Slice(20, 4);
            if (!blobTag.SequenceEqual(MagicTxcbReversed)) throw new FormatException("missing TXCB blob");

            var metaCount = BinaryPrimitives.ReadUInt16LittleEndian(data[26..]);
            ulong metaOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[28..]);
            ulong dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[32..]);
            ulong dataSize = BinaryPrimitives.ReadUInt32LittleEndian(data[36..]);
            if (metaCount < 1) throw new FormatException("missing TXCH metadata");
            if (dataOffset > dataLen || dataSize > dataLen - dataOffset)
                throw new FormatException("data out of range");
            if (metaOffset < 44 || metaOffset > dataLen || dataLen - metaOffset < 8)
                throw new FormatException("metadata out of range");

            if (!data.Slice((int)metaOffset, 4).SequenceEqual(MagicTxchReversed))
                throw new FormatException("metadata is not TXCH");

            var packed = BinaryPrimitives.ReadUInt16LittleEndian(data[(int)(metaOffset + 4)..]);
            ulong payloadOffset = BinaryPrimitives.ReadUInt16LittleEndian(data[(int)(metaOffset + 6)..]);
            var txch = metaOffset + payloadOffset;
            if (txch < metaOffset || txch > dataLen || dataLen - txch < 0x3C)
                throw new FormatException("txch header out of range");

            var widthU = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(txch + 0x18)..]);
            var heightU = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(txch + 0x1C)..]);
            var depth = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(txch + 0x20)..]);
            var slices = BinaryPrimitives.ReadUInt16LittleEndian(data[(int)(txch + 0x24)..]);
            var mips = data[(int)(txch + 0x26)];
            var colorProfile = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(txch + 0x30)..]);

            var edgeLimit = (uint)Math.Clamp(maxEdge, 1, 8192);
            var pixelLimit = Math.Max(1L, maxPixels);
            if (widthU == 0 || heightU == 0 || widthU > edgeLimit || heightU > edgeLimit ||
                (long)widthU * heightU > pixelLimit)
                throw new FormatException($"bad size {widthU}x{heightU} (limit {edgeLimit}, {pixelLimit} px)");
            var width = (int)widthU;
            var height = (int)heightU;

            ulong sliceListStart = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(txch + 0x38)..]);
            var sliceRecord = txch + sliceListStart;
            if (sliceRecord < txch || sliceRecord > dataLen || dataLen - sliceRecord < 8)
                throw new FormatException("slice record out of range");

            var encoding = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)sliceRecord..]);
            ulong mipRecordRel = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(sliceRecord + 4)..]);
            var mipRecord = txch + mipRecordRel;
            if (mipRecord < txch || mipRecord > dataLen || dataLen - mipRecord < 8)
                throw new FormatException("mip record out of range");

            ulong mipSize = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)mipRecord..]);
            ulong mipOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)(mipRecord + 4)..]);
            _ = depth;
            _ = slices;
            _ = mips;
            _ = packed;
            _ = colorProfile;
            _ = headerSize;

            if (mipOffset > dataSize || mipSize > dataSize - mipOffset)
                throw new FormatException($"mip out of data bounds: offset={mipOffset}, size={mipSize}, dataSize={dataSize}");

            var expected = ExpectedSize(encoding, width, height);
            if (expected is { } need && mipSize < (ulong)need)
                throw new FormatException($"mip too small: {mipSize} < {need} (encoding {encoding})");

            var sliceStart = dataOffset + mipOffset;
            if (sliceStart > dataLen || mipSize > dataLen - sliceStart || mipSize > int.MaxValue)
                throw new FormatException("mip slice out of file bounds");

            var source = data.Slice((int)sliceStart, (int)mipSize);
            var decoded = DecodeSlice(source, width, height, encoding)
                          ?? throw new FormatException($"unsupported encoding {encoding}");

            texture = decoded;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int? ExpectedSize(uint encoding, int width, int height)
    {
        var blocks = ((width + 3) / 4) * ((height + 3) / 4);
        return encoding switch
        {
            0 or 3 or 4 => blocks * 8,
            1 or 2 or 5 or 6 or 7 or 8 or 9 => blocks * 16,
            13 => width * height * 4,
            14 or 15 => width * height * 2,
            19 or 20 => width * height,
            _ => null,
        };
    }

    // 缩略图加载是多线程并发，解码器复用但按线程隔离避免共享内部状态。
    private static readonly ThreadLocal<BcDecoder> Decoders = new(() => new BcDecoder());

    private static DecodedTexture? DecodeSlice(ReadOnlySpan<byte> source, int width, int height, uint encoding)
    {
        var format = encoding switch
        {
            0 => CompressionFormat.Bc1,
            1 => CompressionFormat.Bc2,
            2 => CompressionFormat.Bc3,
            3 => CompressionFormat.Bc4,
            4 => CompressionFormat.Bc4,
            5 => CompressionFormat.Bc5,
            6 => CompressionFormat.Bc5,
            7 => CompressionFormat.Bc6U,
            8 => CompressionFormat.Bc6S,
            9 => CompressionFormat.Bc7,
            _ => (CompressionFormat?)null,
        };

        if (format is { } fmt)
        {
            var colors = Decoders.Value!.DecodeRaw(source.ToArray(), width, height, fmt);
            var bgra = new byte[width * height * 4];
            for (var i = 0; i < colors.Length; i++)
            {
                bgra[i * 4 + 0] = colors[i].b;
                bgra[i * 4 + 1] = colors[i].g;
                bgra[i * 4 + 2] = colors[i].r;
                bgra[i * 4 + 3] = colors[i].a;
            }

            return new DecodedTexture(width, height, bgra);
        }

        // 未压缩格式（R8G8B8A8 / R8 / A8 / B5G6R5 / B5G5R5A1）
        return encoding switch
        {
            13 => new DecodedTexture(width, height, CopyRgba(source, width, height)),
            19 => new DecodedTexture(width, height, CopyGray(source, width, height)),
            20 => new DecodedTexture(width, height, CopyAlpha(source, width, height)),
            14 => new DecodedTexture(width, height, Copy565(source, width, height)),
            15 => new DecodedTexture(width, height, Copy5551(source, width, height)),
            _ => null,
        };
    }

    private static byte[] CopyRgba(ReadOnlySpan<byte> source, int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            bgra[i * 4 + 0] = source[i * 4 + 2];
            bgra[i * 4 + 1] = source[i * 4 + 1];
            bgra[i * 4 + 2] = source[i * 4 + 0];
            bgra[i * 4 + 3] = source[i * 4 + 3];
        }

        return bgra;
    }

    private static byte[] CopyGray(ReadOnlySpan<byte> source, int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            bgra[i * 4 + 0] = bgra[i * 4 + 1] = bgra[i * 4 + 2] = source[i];
            bgra[i * 4 + 3] = 255;
        }

        return bgra;
    }

    private static byte[] CopyAlpha(ReadOnlySpan<byte> source, int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++) bgra[i * 4 + 3] = source[i];
        return bgra;
    }

    private static byte[] Copy565(ReadOnlySpan<byte> source, int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var v = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);
            bgra[i * 4 + 2] = (byte)(((v >> 11) & 0x1F) * 255 / 31);
            bgra[i * 4 + 1] = (byte)(((v >> 5) & 0x3F) * 255 / 63);
            bgra[i * 4 + 0] = (byte)((v & 0x1F) * 255 / 31);
            bgra[i * 4 + 3] = 255;
        }

        return bgra;
    }

    private static byte[] Copy5551(ReadOnlySpan<byte> source, int width, int height)
    {
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var v = BinaryPrimitives.ReadUInt16LittleEndian(source[(i * 2)..]);
            bgra[i * 4 + 2] = (byte)(((v >> 11) & 0x1F) * 255 / 31);
            bgra[i * 4 + 1] = (byte)(((v >> 6) & 0x1F) * 255 / 31);
            bgra[i * 4 + 0] = (byte)(((v >> 1) & 0x1F) * 255 / 31);
            bgra[i * 4 + 3] = (v & 1) != 0 ? (byte)255 : (byte)0;
        }

        return bgra;
    }
}
