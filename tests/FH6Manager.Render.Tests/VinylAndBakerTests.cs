using FH6Manager.Render.Baking;
using FH6Manager.Render.Livery;
using FH6Manager.Render.Models;
using SkiaSharp;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class VinylAndBakerTests
{
    [Theory]
    [InlineData((ushort)101, "A_01.modelbin")]
    [InlineData((ushort)136, "A_36.modelbin")]
    [InlineData((ushort)228, "B_28.modelbin")]
    [InlineData((ushort)1101, "K_01.modelbin")]
    [InlineData((ushort)2000, "T_01.modelbin")]
    [InlineData((ushort)2104, "U_04.modelbin")]
    [InlineData((ushort)2205, "U_45.modelbin")]
    [InlineData((ushort)2236, "U_76.modelbin")]
    [InlineData((ushort)2305, "V_05.modelbin")]
    [InlineData((ushort)2319, "V_19.modelbin")]
    [InlineData((ushort)2401, "V_51.modelbin")]
    [InlineData((ushort)2419, "V_69.modelbin")]
    [InlineData((ushort)2903, "OO_03.modelbin")]
    [InlineData((ushort)3000, "PP_01.modelbin")]
    [InlineData((ushort)3801, "XX_01.modelbin")]
    [InlineData((ushort)(0x8000 | 101), null)]
    [InlineData((ushort)0, null)]
    [InlineData((ushort)100, null)]
    public void ResolvesShapeIdToVinylZipEntryName(ushort shapeId, string? expected)
    {
        Assert.Equal(expected, VinylMeshLibrary.ResolveEntryName(shapeId));
    }

    [Fact]
    public void DetectsRasterDecalHighBit()
    {
        Assert.True(VinylMeshLibrary.IsRasterDecal(0x8000 | 230));
        Assert.True(VinylMeshLibrary.IsRasterDecal(0xA715));
        Assert.False(VinylMeshLibrary.IsRasterDecal(101));
        Assert.False(VinylMeshLibrary.IsRasterDecal(2000));
    }

    [Fact]
    public void ZoneNamesFollowZeroBasedMasksXmlOrder()
    {
        Assert.Equal("Front", LiveryDetailDocument.ZoneNames[0]);
        Assert.Equal("Back", LiveryDetailDocument.ZoneNames[1]);
        Assert.Equal("Top", LiveryDetailDocument.ZoneNames[2]);
        Assert.Equal("Left", LiveryDetailDocument.ZoneNames[3]);
        Assert.Equal("Right", LiveryDetailDocument.ZoneNames[4]);
        Assert.Equal("Wing", LiveryDetailDocument.ZoneNames[5]);
        Assert.Equal("Glass_Front", LiveryDetailDocument.ZoneNames[6]);
        Assert.Equal("Glass_Right", LiveryDetailDocument.ZoneNames[10]);
    }

    [Fact]
    public void BakerProducesValidPngAndAppliesDstOutMask()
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
                // 红色底块 + 居中镂空遮罩（Flags = 0x01）
                new LiveryLeafLayer(0x02, 101, 0, 0, 0, 2, 2, 0, new RgbaColor(255, 0, 0, 255), 0x00),
                new LiveryLeafLayer(0x02, 101, 0, 0, 0, 1, 1, 0, new RgbaColor(0, 0, 0, 255), 0x01),
            ],
        };

        var doc = new LiveryDetailDocument
        {
            Version = 2,
            CarOrdinal = 4156,
            ArtworkOffset = 0,
            ArtworkSize = 0,
            ParsedEndOffset = 0,
            Zones = zones,
            StatsCounts = new uint[11],
            PaintSlots = [],
            BodyBaseColor = null,
            TotalLeaves = 2,
            TotalMaskLeaves = 1,
        };

        var baked = LiveryPreviewBaker.Bake(doc, masks: null, vinyls: null, size: 256);
        Assert.Equal(256, baked.Width);
        Assert.Equal(256, baked.Height);
        Assert.Equal(2, baked.LayersDrawn);

        using var bodyBmp = SKBitmap.Decode(baked.BodyPng);
        Assert.NotNull(bodyBmp);
        // 画布 256 => scale=0.25；红块半径 32px（[96..160]），遮罩半径 16px（[112..144]）
        Assert.Equal(0, bodyBmp.GetPixel(128, 128).Alpha);
        Assert.Equal(255, bodyBmp.GetPixel(128, 152).Alpha);
        Assert.True(bodyBmp.GetPixel(128, 152).Red > 200);
    }

    [Fact]
    public void BakerDoesNotDoubleRotateWhenZoneRootCarriesRotation()
    {
        var emptyGroup = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null, Children = [],
        };
        var zones = Enumerable.Range(0, LiveryDetailParser.ZoneCount).Select(_ => emptyGroup).ToList();
        // Zone 4 = Right, root rotation is already 180 deg; leaf at (+200, 0) lands at (-200, 0) after single 180 deg rotation.
        zones[4] = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 180f, Skew = 0, Flags = 0, ExtraFlag = null,
            Children =
            [
                new LiveryLeafLayer(0x02, 101, 0f, 200f, 0f, 1f, 1f, 0f, new RgbaColor(0, 255, 0, 255), 0x00),
            ],
        };

        var masks = new LiveryMasksDefinition(new Dictionary<string, LiveryMaskZone>(StringComparer.OrdinalIgnoreCase)
        {
            ["Right"] = new("Right", Valid: true, OriginX: -512f, OriginY: 0f, Top: 512f, Bottom: -512f, Left: -512f, Right: 512f, XAxis: "X", YAxis: "Y", XScale: 1f, YScale: 1f, Rotation: 180f),
        });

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

        // 256px => scale=0.25, origin=(-512+1024, 512)*0.25=(128, 128).
        // Single 180° rotation: (-200, 0) => x = 128 - 50 = 78. Double 360° would land at x = 128 + 50 = 178.
        var baked = LiveryPreviewBaker.Bake(doc, masks, vinyls: null, size: 256);
        using var bmp = SKBitmap.Decode(baked.BodyPng);
        Assert.NotNull(bmp);
        Assert.Equal(255, bmp.GetPixel(78, 128).Alpha);
        Assert.Equal(0, bmp.GetPixel(178, 128).Alpha);
    }

    [Fact]
    public void BakerZeroCopyMaskClipsCorrectlyAndReusesZoneMaskCache()
    {
        var root = Path.Combine(Path.GetTempPath(), "fh6_mask_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // 构造 8x8 左白(255)右黑(0)的 BC4 burG 遮罩：2x2 个 4x4 BC4 块，每块 8 字节。
            var blocks = new byte[4 * 8];
            // 行 0 列 0 (左) 与 行 1 列 0 (左)：全白 [255, 255, 0..0]
            blocks[0] = 255; blocks[1] = 255;
            blocks[16] = 255; blocks[17] = 255;
            // 右列保持全 0 (全透明)

            var swatch = BuildSyntheticBc4BurG(8, 8, blocks);
            var zipPath = Path.Combine(root, "mask_car.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("LiveryMasks/front.swatchbin");
                using var s = entry.Open();
                s.Write(swatch);
            }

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
                    // 覆盖整个 256×256 画布的大红块
                    new LiveryLeafLayer(0x02, 101, 0, 0, 0, 10, 10, 0, new RgbaColor(255, 0, 0, 255), 0x00),
                ],
            };
            var doc = new LiveryDetailDocument
            {
                Version = 2,
                CarOrdinal = 4156,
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

            var fi = new FileInfo(zipPath);
            using var maskCache = new CarZoneMaskCache(zipPath, fi.Length, fi.LastWriteTimeUtc.Ticks);

            var first = LiveryPreviewBaker.Bake(doc, masks: null, vinyls: null, size: 256, carZipPath: zipPath, maskCache: maskCache);
            Assert.Equal(1, maskCache.CachedEntryCount);

            var second = LiveryPreviewBaker.Bake(doc, masks: null, vinyls: null, size: 256, carZipPath: zipPath, maskCache: maskCache);
            Assert.Equal(1, maskCache.CachedEntryCount);
            Assert.Equal(first.BodyPng, second.BodyPng);

            using var bmp = SKBitmap.Decode(first.BodyPng);
            Assert.NotNull(bmp);
            Assert.Equal(256, bmp.Width);
            Assert.Equal(256, bmp.Height);
            // 左侧在遮罩白色区域内应为不透明红色；右侧在遮罩黑色区域内应被 DstIn 裁剪为全透明。
            var leftPx = bmp.GetPixel(64, 128);
            var rightPx = bmp.GetPixel(192, 128);
            Assert.Equal(255, leftPx.Alpha);
            Assert.True(leftPx.Red > 200);
            Assert.Equal(0, rightPx.Alpha);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private static byte[] BuildSyntheticBc4BurG(int width, int height, byte[] blocks)
    {
        const int txchLen = 0x40 + 12 + 12;
        const int headerSize = 20 + 24 + 8 + txchLen;
        var buffer = new byte[headerSize + blocks.Length];
        var span = buffer.AsSpan();

        System.Text.Encoding.ASCII.GetBytes("burG").CopyTo(span);
        span[4] = 1;
        span[5] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[8..], headerSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)buffer.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 1);

        System.Text.Encoding.ASCII.GetBytes("BCXT").CopyTo(span[20..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[26..], 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[28..], 44);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[32..], (uint)headerSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[36..], (uint)blocks.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)blocks.Length);

        System.Text.Encoding.ASCII.GetBytes("HCXT").CopyTo(span[44..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[48..], (ushort)(txchLen << 4));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[50..], 8);

        var txch = 52;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x00)..], 0x38);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x04)..], 0x40 + 12 + 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x18)..], (uint)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x1C)..], (uint)height);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x20)..], 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(span[(txch + 0x24)..], 1);
        span[txch + 0x26] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x38)..], 0x40);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(txch + 0x3C)..], 0x44);

        var slice = txch + 0x40;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[slice..], 3); // BC4
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(slice + 4)..], 0x4C);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(slice + 8)..], uint.MaxValue);

        var mip = txch + 0x40 + 12;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[mip..], (uint)blocks.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(mip + 4)..], 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(span[(mip + 8)..], uint.MaxValue);

        blocks.CopyTo(span[headerSize..]);
        return buffer;
    }

    [Fact]
    public void BakerShortCircuitsEmptyGlassPlaneAndBakesBothPlanesInParallel()
    {
        var emptyGroup = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null, Children = [],
        };

        // 1) 仅车身有图层、车窗 0 层：GlassPng 必须短路为空数组
        var bodyOnlyZones = Enumerable.Range(0, LiveryDetailParser.ZoneCount).Select(_ => emptyGroup).ToList();
        bodyOnlyZones[0] = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null,
            Children = [new LiveryLeafLayer(0x02, 101, 0, 0, 0, 2, 2, 0, new RgbaColor(255, 0, 0, 255), 0x00)],
        };
        var bodyOnlyDoc = new LiveryDetailDocument
        {
            Version = 2, CarOrdinal = 4156, ArtworkOffset = 0, ArtworkSize = 0, ParsedEndOffset = 0,
            Zones = bodyOnlyZones, StatsCounts = new uint[11], PaintSlots = [], BodyBaseColor = null,
            TotalLeaves = 1, TotalMaskLeaves = 0,
        };

        var bodyOnly = LiveryPreviewBaker.Bake(bodyOnlyDoc, masks: null, vinyls: null, size: 256);
        Assert.NotEmpty(bodyOnly.BodyPng);
        Assert.Empty(bodyOnly.GlassPng);
        Assert.Equal(1, bodyOnly.LayersDrawn);

        // 2) 车身与车窗均有图层：Parallel.Invoke 并行烘焙两张有效 PNG
        var bothZones = bodyOnlyZones.ToList();
        bothZones[6] = new LiveryGroupNode
        {
            PosX = 0, PosY = 0, ScaleX = 1, ScaleY = 1, RotationDeg = 0, Skew = 0, Flags = 0, ExtraFlag = null,
            Children = [new LiveryLeafLayer(0x02, 101, 0, 0, 0, 2, 2, 0, new RgbaColor(0, 128, 255, 255), 0x00)],
        };
        var bothDoc = new LiveryDetailDocument
        {
            Version = 2, CarOrdinal = 4156, ArtworkOffset = 0, ArtworkSize = 0, ParsedEndOffset = 0,
            Zones = bothZones, StatsCounts = new uint[11], PaintSlots = [], BodyBaseColor = null,
            TotalLeaves = 2, TotalMaskLeaves = 0,
        };

        var both = LiveryPreviewBaker.Bake(bothDoc, masks: null, vinyls: null, size: 256);
        Assert.NotEmpty(both.BodyPng);
        Assert.NotEmpty(both.GlassPng);
        Assert.Equal(2, both.LayersDrawn);

        using var glassBmp = SKBitmap.Decode(both.GlassPng);
        Assert.NotNull(glassBmp);
        Assert.Equal(255, glassBmp.GetPixel(128, 128).Alpha);
        Assert.True(glassBmp.GetPixel(128, 128).Blue > 200);
    }
}
