using System.Buffers.Binary;
using System.Text;
using FH6Manager.Render.Containers;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class GrubContainerTests
{
    [Fact]
    public void ParsesBlobTableAndMetadataRelativeToEntry()
    {
        var buf = new byte[256];
        "burG"u8.CopyTo(buf);
        buf[4] = 1; // major
        buf[5] = 1; // minor
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), 128); // headerSize
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), (uint)buf.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16), 1); // blobCount

        // Blob[0]: Tag "Mesh" reversed = "hseM"
        "hseM"u8.CopyTo(buf.AsSpan(20));
        buf[24] = 1;
        buf[25] = 12;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(26), 2); // metaCount
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(28), 64); // metaOffset
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(32), 128); // dataOffset
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(36), 16); // dataSize

        // Meta[0] at 64: "Name" reversed = "emaN", rel=16 -> payload at 80
        "emaN"u8.CopyTo(buf.AsSpan(64));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(68), (ushort)(8 << 4));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(70), 16);
        Encoding.ASCII.GetBytes("body_a\0\0").CopyTo(buf, 80);

        // Meta[1] at 72: "Id  " reversed = "  dI", rel=16 -> payload at 88
        "  dI"u8.CopyTo(buf.AsSpan(72));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(76), (ushort)(4 << 4));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(78), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(88), 42u);

        var grub = GrubContainer.Parse(buf);
        Assert.Single(grub.Blobs);
        var blob = grub.Blobs[0];
        Assert.Equal("Mesh", blob.Tag);
        Assert.Equal("1.12", blob.VersionText);
        Assert.Equal("body_a", blob.TryGetName(grub.RawData));
        Assert.Equal(42u, blob.TryGetId(grub.RawData));
    }

    [Fact]
    public void RejectsNonBurGData()
    {
        Assert.Throws<FormatException>(() => GrubContainer.Parse(new byte[32]));
    }

    [Fact]
    public void RejectsOverlappingMetadataExceedingGlobalLimit()
    {
        // 1,100 blobs each pointing to the same 500-item metadata table = 550,000 > 500,000
        const int blobCount = 1_100;
        const ushort metaCount = 500;
        var metaOffset = GrubContainer.HeaderBytes + blobCount * GrubContainer.BlobRecordBytes;
        var totalSize = metaOffset + metaCount * 8;
        var buf = new byte[totalSize];
        "burG"u8.CopyTo(buf);
        buf[4] = 1;
        buf[5] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8), (uint)metaOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(16), (uint)blobCount);

        for (var i = 0; i < blobCount; i++)
        {
            var off = GrubContainer.HeaderBytes + i * GrubContainer.BlobRecordBytes;
            "hseM"u8.CopyTo(buf.AsSpan(off));
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 6), metaCount);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 8), (uint)metaOffset);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 12), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off + 16), 0);
        }

        var ex = Assert.Throws<FormatException>(() => GrubContainer.Parse(buf));
        Assert.Contains("exceeds limit", ex.Message);
    }
}
