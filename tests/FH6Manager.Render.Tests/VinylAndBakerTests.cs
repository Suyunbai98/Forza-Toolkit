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
}
