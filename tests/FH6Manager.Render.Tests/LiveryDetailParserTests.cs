using System.Buffers.Binary;
using FH6Manager.Render.Livery;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class LiveryDetailParserTests
{
    private static void WriteGroupHeader(MemoryStream ms, float px, float py, float sx, float rot, byte flags, float? sy, ushort childCount, byte[] bitset, byte? extraFlag)
    {
        Span<byte> f = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(f, px); ms.Write(f);
        BinaryPrimitives.WriteSingleLittleEndian(f, py); ms.Write(f);
        BinaryPrimitives.WriteSingleLittleEndian(f, sx); ms.Write(f);
        BinaryPrimitives.WriteSingleLittleEndian(f, rot); ms.Write(f);
        ms.WriteByte(flags);
        if ((flags & 0x10) != 0 && sy.HasValue)
        {
            BinaryPrimitives.WriteSingleLittleEndian(f, sy.Value); ms.Write(f);
        }
        Span<byte> cc = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(cc, childCount); ms.Write(cc);
        Span<byte> bl = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bl, (uint)bitset.Length); ms.Write(bl);
        ms.Write(bitset);
        if ((flags & 0x20) != 0 && extraFlag.HasValue)
            ms.WriteByte(extraFlag.Value);
    }

    private static void WriteLeaf(MemoryStream ms, ushort shapeId, float px, float py, float sx, float sy, byte r, byte g, byte b, byte a, byte flags)
    {
        var leaf = new byte[32];
        leaf[0] = 0x02;
        BinaryPrimitives.WriteUInt16LittleEndian(leaf.AsSpan(1), shapeId);
        BinaryPrimitives.WriteSingleLittleEndian(leaf.AsSpan(7), px);
        BinaryPrimitives.WriteSingleLittleEndian(leaf.AsSpan(11), py);
        BinaryPrimitives.WriteSingleLittleEndian(leaf.AsSpan(15), sx);
        BinaryPrimitives.WriteSingleLittleEndian(leaf.AsSpan(19), sy);
        leaf[27] = r; leaf[28] = g; leaf[29] = b; leaf[30] = a; leaf[31] = flags;
        ms.Write(leaf);
    }

    [Fact]
    public void ParsesNestedGroupsNonUniformScaleAndMaskLeafWithZeroByteDiff()
    {
        var art = new MemoryStream();
        // Zone 0: empty
        WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 0, [], null);
        // Zone 1 (Back): 2 children (child0 = nested 0x30 normal group with ExtraFlag=0x01 containing 1 achromatic mask leaf; child1 = normal leaf)
        WriteGroupHeader(art, 10, 20, 2, 0, 0x00, null, 2, [0b01], null);
        WriteGroupHeader(art, 5, 0, 1, 0, 0x30, 0.5f, 1, [0], 0x01);
        // BGRA byte order in C_livery leaf: achromatic black (0, 0, 0, 255) with trailing mask bit 0x01
        WriteLeaf(art, shapeId: 12, px: 3, py: 4, sx: 1, sy: 1, r: 0, g: 0, b: 0, a: 255, flags: 0x01);
        WriteLeaf(art, shapeId: 7, px: 0, py: 0, sx: 1, sy: 1, r: 255, g: 128, b: 0, a: 200, flags: 0x00);
        // Zones 2..10: empty
        for (var z = 2; z < 11; z++)
            WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 0, [], null);

        var artBytes = art.ToArray();
        var payload = new MemoryStream();
        // vlrc 26B header
        payload.Write("vlrc"u8);
        var hdr = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0), 2);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(12), 4156);
        payload.Write(hdr);
        // dummy yrvl + artworkSize + gyvl
        payload.Write("yrvl"u8);
        payload.Write(new byte[17]);
        var artLenBuf = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(artLenBuf, (uint)(artBytes.Length + 4));
        payload.Write(artLenBuf);
        payload.Write("gyvl"u8);
        payload.Write(artBytes);
        // yrvl stats
        payload.Write("yrvl"u8);
        var stats = new byte[11 * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(stats.AsSpan(4), 2);
        payload.Write(stats);

        var doc = LiveryDetailParser.ParsePayload(payload.ToArray());
        Assert.Equal(4156, doc.CarOrdinal);
        Assert.Equal(0, doc.ByteDiff);
        Assert.Equal(2, doc.TotalLeaves);
        Assert.Equal(1, doc.TotalMaskLeaves);
        Assert.Equal(2u, doc.StatsCounts[1]);

        var front = doc.FlattenZone(1);
        Assert.Equal(2, front.Count);
        Assert.True(front[0].IsMask);
        Assert.False(front[1].IsMask);
        Assert.Equal(12, front[0].ShapeId);
        // Leaf (3,4) -> subGroup (scale 1, 0.5, trans 5,0) = (8, 2) -> zone (scale 2, trans 10,20) = (26, 24)
        Assert.InRange(front[0].Transform.M31, 25.9f, 26.1f);
        Assert.InRange(front[0].Transform.M32, 23.9f, 24.1f);
    }

    [Fact]
    public void MaskGroupBit0x40InheritsToChromaticChildrenWhileStandaloneChromaticBit0IsNotMask()
    {
        var emptyGroup = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null, Children = [],
        };
        var zones = Enumerable.Range(0, LiveryDetailParser.ZoneCount).Select(_ => emptyGroup).ToList();
        zones[0] = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0x20, ExtraFlag = 0x01,
            Children =
            [
                // Normal 0x20 group with ExtraFlag=0x01 must NOT mask chromatic child
                new LiveryLeafLayer(0x02, 101, 0, 0, 0, 1, 1, 0, new RgbaColor(255, 64, 32, 255), 0x00),
                // Standalone chromatic leaf with trailing Flags=0x01 clears ambiguous mask state
                new LiveryLeafLayer(0x02, 102, 0, 0, 0, 1, 1, 0, new RgbaColor(40, 180, 255, 255), 0x01),
                // Standalone achromatic leaf with trailing Flags=0x01 IS a mask
                new LiveryLeafLayer(0x02, 103, 0, 0, 0, 1, 1, 0, new RgbaColor(0, 0, 0, 255), 0x01),
                // 0x60 mask group inherits mask state to chromatic child
                new LiveryGroupNode
                {
                    PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0x60, ExtraFlag = 0x01,
                    Children =
                    [
                        new LiveryLeafLayer(0x02, 104, 0, 0, 0, 1, 1, 0, new RgbaColor(255, 0, 128, 255), 0x00),
                    ],
                },
            ],
        };

        var doc = new LiveryDetailDocument
        {
            Version = 2,
            CarOrdinal = 4175,
            ArtworkOffset = 0,
            ArtworkSize = 0,
            ParsedEndOffset = 0,
            Zones = zones,
            StatsCounts = new uint[11],
            PaintSlots = [],
            BodyBaseColor = null,
            TotalLeaves = 4,
            TotalMaskLeaves = 2,
        };

        var flat = doc.FlattenZone(0);
        Assert.Equal(4, flat.Count);
        Assert.False(flat[0].IsMask);
        Assert.False(flat[1].IsMask);
        Assert.True(flat[2].IsMask);
        Assert.True(flat[3].IsMask);
    }

    [Fact]
    public void Parses27ByteBgraPaintSlotsAndRespectsPrimaryEnabled()
    {
        static byte[] BuildPayload(bool primaryBodyEnabled)
        {
            var art = new MemoryStream();
            for (var z = 0; z < 11; z++)
                WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 0, [], null);
            var artBytes = art.ToArray();

            var payload = new MemoryStream();
            payload.Write("vlrc"u8);
            var hdr = new byte[22];
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0), 2);
            BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(12), 4221);
            payload.Write(hdr);
            payload.Write("yrvl"u8);
            payload.Write(new byte[17]);
            var artLenBuf = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(artLenBuf, (uint)(artBytes.Length + 4));
            payload.Write(artLenBuf);
            payload.Write("gyvl"u8);
            payload.Write(artBytes);
            payload.Write("yrvl"u8);
            payload.Write(new byte[11 * 4]);

            // Paint chunk: 'yrvl' + mode(0) + type(2) + count(2) + 6B reserved
            payload.Write("yrvl"u8);
            var pHdr = new byte[10];
            pHdr[0] = 0; pHdr[1] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(pHdr.AsSpan(2), 2);
            payload.Write(pHdr);

            // Slot 0: Primary body hash, BGRA = (0xCD, 0xC1, 0x34, 0xFF) => RGBA = (#34, #C1, #CD), Secondary BGRA = (0x61, 0x18, 0x00, 0xFF) => RGBA = (#00, #18, #61)
            var rec0 = new byte[27];
            BinaryPrimitives.WriteUInt64LittleEndian(rec0.AsSpan(0), 0xF7DBE8A7C839A675UL);
            rec0[8] = 2;
            rec0[9] = (byte)(primaryBodyEnabled ? 1 : 0);
            rec0[10] = 0xCD; rec0[11] = 0xC1; rec0[12] = 0x34; rec0[13] = 0xFF;
            rec0[14] = 1;
            rec0[15] = 0x61; rec0[16] = 0x18; rec0[17] = 0x00; rec0[18] = 0xFF;
            BinaryPrimitives.WriteUInt32LittleEndian(rec0.AsSpan(19), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(rec0.AsSpan(23), 51);
            payload.Write(rec0);

            // Slot 1: Caliper/accent slot enabled (must NOT override stock body paint when slot 0 is disabled)
            var rec1 = new byte[27];
            BinaryPrimitives.WriteUInt64LittleEndian(rec1.AsSpan(0), 0x1122334455667788UL);
            rec1[8] = 2;
            rec1[9] = 1;
            rec1[10] = 0x00; rec1[11] = 0x00; rec1[12] = 0xFF; rec1[13] = 0xFF;
            BinaryPrimitives.WriteUInt32LittleEndian(rec1.AsSpan(19), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(rec1.AsSpan(23), 456);
            payload.Write(rec1);

            return payload.ToArray();
        }

        var enabledDoc = LiveryDetailParser.ParsePayload(BuildPayload(primaryBodyEnabled: true));
        Assert.Equal(2, enabledDoc.PaintSlots.Count);
        Assert.Equal(new RgbaColor(0x34, 0xC1, 0xCD, 0xFF), enabledDoc.BodyBaseColor);
        Assert.Equal(new RgbaColor(0x00, 0x18, 0x61, 0xFF), enabledDoc.BodySecondaryColor);
        Assert.Equal(51u, enabledDoc.BodyFinishCode);
        Assert.Equal(51u, enabledDoc.PaintSlots[0].MaterialId);
        Assert.True(enabledDoc.PaintSlots[0].PrimaryEnabled);

        var stockDoc = LiveryDetailParser.ParsePayload(BuildPayload(primaryBodyEnabled: false));
        Assert.Null(stockDoc.BodyBaseColor);
        Assert.Null(stockDoc.BodySecondaryColor);
        Assert.Equal(0u, stockDoc.BodyFinishCode);
        Assert.False(stockDoc.PaintSlots[0].PrimaryEnabled);
    }

    [Fact]
    public void BuildAffineUsesLinearShearWithoutTanWraparound()
    {
        var emptyGroup = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null, Children = [],
        };
        var zones = Enumerable.Range(0, LiveryDetailParser.ZoneCount).Select(_ => emptyGroup).ToList();
        zones[0] = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null,
            Children =
            [
                new LiveryLeafLayer(0x02, 101, 0f, 0f, 0f, 1f, 0.25f, 2.0f, RgbaColor.White, 0x00),
            ],
        };

        var doc = new LiveryDetailDocument
        {
            Version = 2,
            CarOrdinal = 4175,
            ArtworkOffset = 0,
            ArtworkSize = 0,
            ParsedEndOffset = 0,
            Zones = zones,
            StatsCounts = new uint[11],
            PaintSlots = [],
            BodyBaseColor = null,
            TotalLeaves = 1,
            TotalMaskLeaves = 0,
        };

        var flat = doc.FlattenZone(0);
        // Linear shear: M21 = sy * skew = 0.25 * 2.0 = 0.5 (not 0.25 * tan(2.0) ≈ -0.546)
        Assert.InRange(flat[0].Transform.M21, 0.499f, 0.501f);
        Assert.InRange(flat[0].Transform.M22, 0.249f, 0.251f);
    }

    [Fact]
    public void RejectsDeeplyNestedGroupsExceedingMaxDepth()
    {
        var art = new MemoryStream();
        // Zone 0: chain of MaxGroupDepth + 2 nested groups
        var depth = LiveryDetailParser.MaxGroupDepth + 2;
        for (var i = 0; i < depth; i++)
            WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 1, [0b01], null);
        WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 0, [], null);
        for (var z = 1; z < 11; z++)
            WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 0, [], null);

        var artBytes = art.ToArray();
        var payload = new MemoryStream();
        payload.Write("vlrc"u8);
        var hdr = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0), 2);
        payload.Write(hdr);
        var artLenBuf = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(artLenBuf, (uint)(artBytes.Length + 4));
        payload.Write(artLenBuf);
        payload.Write("gyvl"u8);
        payload.Write(artBytes);

        var ex = Assert.Throws<FormatException>(() => LiveryDetailParser.ParsePayload(payload.ToArray()));
        Assert.Contains("嵌套深度", ex.Message);
    }

    [Fact]
    public void HandlesMaxUIntArtworkSizeWithoutOverflow()
    {
        var art = new MemoryStream();
        for (var z = 0; z < 11; z++)
            WriteGroupHeader(art, 0, 0, 1, 0, 0x00, null, 0, [], null);

        var payload = new MemoryStream();
        payload.Write("vlrc"u8);
        var hdr = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0), 2);
        payload.Write(hdr);
        var artLenBuf = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(artLenBuf, 0xFFFF_FFFFu);
        payload.Write(artLenBuf);
        payload.Write("gyvl"u8);
        payload.Write(art.ToArray());

        var doc = LiveryDetailParser.ParsePayload(payload.ToArray());
        Assert.Equal(0xFFFF_FFFFu, doc.ArtworkSize);
        Assert.Equal(0, doc.TotalLeaves);
        Assert.True(doc.ByteDiff < 0);
    }

    [Fact]
    public void FlattenZoneSkipsNonFiniteTransformNodesSafely()
    {
        var emptyGroup = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null, Children = [],
        };
        var zones = Enumerable.Range(0, LiveryDetailParser.ZoneCount).Select(_ => emptyGroup).ToList();
        zones[0] = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null,
            Children =
            [
                new LiveryLeafLayer(0x02, 10, 0f, float.NaN, 0f, 1f, 1f, 0f, RgbaColor.White, 0x00),
                new LiveryGroupNode
                {
                    PosX = float.PositiveInfinity, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null,
                    Children = [new LiveryLeafLayer(0x02, 11, 0f, 0f, 0f, 1f, 1f, 0f, RgbaColor.White, 0x00)],
                },
                new LiveryLeafLayer(0x02, 12, 0f, 1f, 2f, 1f, 1f, 0f, RgbaColor.White, 0x00),
            ],
        };

        var doc = new LiveryDetailDocument
        {
            Version = 2,
            CarOrdinal = 1,
            ArtworkOffset = 0,
            ArtworkSize = 0,
            ParsedEndOffset = 0,
            Zones = zones,
            StatsCounts = new uint[11],
            PaintSlots = [],
            BodyBaseColor = null,
            TotalLeaves = 3,
            TotalMaskLeaves = 0,
        };

        var flat = doc.FlattenZone(0);
        Assert.Single(flat);
        Assert.Equal(12, flat[0].ShapeId);
    }
}
