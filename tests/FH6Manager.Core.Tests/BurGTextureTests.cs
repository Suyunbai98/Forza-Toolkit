using System.Buffers.Binary;
using System.Text;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using FH6Manager.Core.Thumbnails;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class BurGTextureTests
{
    [Fact]
    public void DecodesSyntheticBc7Bundle()
    {
        const int width = 64;
        const int height = 64;

        // 纯红图像
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            rgba[i * 4 + 0] = 255;
            rgba[i * 4 + 1] = 0;
            rgba[i * 4 + 2] = 0;
            rgba[i * 4 + 3] = 255;
        }

        var encoder = new BcEncoder();
        encoder.OutputOptions.GenerateMipMaps = false;
        encoder.OutputOptions.Format = CompressionFormat.Bc7;
        encoder.OutputOptions.Quality = CompressionQuality.Fast;
        var raw = encoder.EncodeToRawBytes(rgba, width, height, PixelFormat.Rgba32);
        var blocks = raw[0];

        var bundle = BuildBundle(width, height, blocks);

        Assert.True(BurGTexture.TryDecode(bundle, out var texture, out var error), error);
        Assert.NotNull(texture);
        Assert.Equal(width, texture!.Width);
        Assert.Equal(height, texture.Height);
        Assert.Equal(width * height * 4, texture.Bgra.Length);

        var center = ((height / 2) * width + width / 2) * 4;
        Assert.True(texture.Bgra[center + 2] > 200); // R
        Assert.True(texture.Bgra[center + 3] > 200); // A
    }

    [Fact]
    public void RejectsGarbage()
    {
        Assert.False(BurGTexture.TryDecode(new byte[] { 1, 2, 3 }, out _, out _));
        Assert.False(BurGTexture.IsBurG(new byte[] { 1, 2, 3, 4 }));
    }

    [Fact]
    public void RejectsOversizedDimensionsAtHeaderCheckWithoutAllocating()
    {
        // 单边超过 DefaultMaxEdge (4096)：仅携带 16 字节假块，必须在头校验阶段直接拒绝，不分配像素缓冲。
        var overEdge = BuildBundle(5000, 64, new byte[16]);
        Assert.False(BurGTexture.TryDecode(overEdge, out var t1, out var err1));
        Assert.Null(t1);
        Assert.Contains("bad size", err1, StringComparison.OrdinalIgnoreCase);

        // 单边放宽到 8192，但总像素 4096 * 4097 > DefaultMaxPixels (16 MP)：同样必须在头校验阶段拒绝。
        var overPixels = BuildBundle(4096, 4097, new byte[16]);
        Assert.False(BurGTexture.TryDecode(
            overPixels,
            out var t2,
            out var err2,
            maxEdge: 8192,
            maxPixels: BurGTexture.DefaultMaxPixels));
        Assert.Null(t2);
        Assert.Contains("bad size", err2, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按 Grub 包 + TXCH(PC, v0) 规格拼一个单 mip、单 slice 的 BC7 纹理。</summary>
    private static byte[] BuildBundle(int width, int height, byte[] blocks)
    {
        const int txchLen = 0x40 + 12 + 12; // 88
        const int headerSize = 20 + 24 + 8 + txchLen;

        var buffer = new byte[headerSize + blocks.Length];
        var span = buffer.AsSpan();

        Encoding.ASCII.GetBytes("burG").CopyTo(span);
        span[4] = 1;
        span[5] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)buffer.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 1);

        // blob record
        Encoding.ASCII.GetBytes("BCXT").CopyTo(span[20..]);
        span[25] = 0; // minor
        BinaryPrimitives.WriteUInt16LittleEndian(span[26..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], 44);   // metadata offset
        BinaryPrimitives.WriteUInt32LittleEndian(span[32..], (uint)headerSize); // data offset
        BinaryPrimitives.WriteUInt32LittleEndian(span[36..], (uint)blocks.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)blocks.Length);

        // metadata record (TXCH)
        Encoding.ASCII.GetBytes("HCXT").CopyTo(span[44..]);
        BinaryPrimitives.WriteUInt16LittleEndian(span[48..], (ushort)(txchLen << 4));
        BinaryPrimitives.WriteUInt16LittleEndian(span[50..], 8);

        var txch = 52;
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x00)..], 0x38);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x04)..], 0x40 + 12 + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x18)..], (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x1C)..], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x20)..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[(txch + 0x24)..], 1);
        span[txch + 0x26] = 1; // mip count
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x38)..], 0x40);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x3C)..], 0x44);

        var slice = txch + 0x40;
        BinaryPrimitives.WriteUInt32LittleEndian(span[slice..], 9); // BC7
        BinaryPrimitives.WriteUInt32LittleEndian(span[(slice + 4)..], 0x4C);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(slice + 8)..], uint.MaxValue);

        var mip = txch + 0x40 + 12;
        BinaryPrimitives.WriteUInt32LittleEndian(span[mip..], (uint)blocks.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(mip + 4)..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(span[(mip + 8)..], uint.MaxValue);

        blocks.CopyTo(span[headerSize..]);
        return buffer;
    }
}
