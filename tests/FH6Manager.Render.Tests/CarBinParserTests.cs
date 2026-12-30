using System.IO.Compression;
using System.Numerics;
using System.Text;
using FH6Manager.Render.Models;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class CarBinParserTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "fh6_carbin_" + Guid.NewGuid().ToString("N"));

    public CarBinParserTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* 忽略 */ }
    }

    [Fact]
    public void ParsesSyntheticCarBinV7AndFiltersStockUpgrades()
    {
        var wheelMatrix = Matrix4x4.CreateTranslation(-0.88f, 0.16f, 1.35f);
        var bytes = BuildSyntheticCarBin(wheelMatrix);

        Assert.True(CarBinParser.TryParse(bytes, out var doc));
        Assert.NotNull(doc);
        Assert.Equal((ushort)7, doc.RootVersion);
        Assert.Equal("test_car", doc.CarName);
        Assert.Equal(3, doc.StandardParts.Count);
        Assert.Single(doc.UpgradableParts);

        var stockModels = doc.GetStockModels();
        // ChunkA: body_a + seatL_a + rotorLF + wheelLF (4); ChunkB: bumperF_a (stock=1) included, wing_race (non-stock) excluded
        Assert.Equal(5, stockModels.Count);
        Assert.Contains(stockModels, x => x.Model.Path.EndsWith("body_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(stockModels, x => x.Model.Path.EndsWith("seatl_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(stockModels, x => x.Model.Path.EndsWith("bumperf_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(stockModels, x => x.Model.Path.EndsWith("wing_race.modelbin", StringComparison.OrdinalIgnoreCase));

        var wheel = stockModels.Single(x => x.PartType == 43).Model;
        Assert.Equal("spindleLF", wheel.ParentBoneName);
        Assert.InRange(wheel.Transform.M41, -0.881f, -0.879f);
        Assert.InRange(wheel.Transform.M42, 0.159f, 0.161f);
        Assert.InRange(wheel.Transform.M43, 1.349f, 1.351f);
    }

    [Theory]
    [InlineData("leather_textured_custom", MaterialRole.Interior)]
    [InlineData("carpet_006", MaterialRole.Interior)]
    [InlineData("fabric_002", MaterialRole.Interior)]
    [InlineData("chrome|dashpadbezels_a", MaterialRole.Chrome)]
    [InlineData("digitalGauge", MaterialRole.Light)]
    public void ClassifiesInteriorMaterialsAccurately(string materialName, MaterialRole expected)
    {
        Assert.Equal(expected, ModelBinParser.ClassifyMaterial(materialName));
    }

    [Fact]
    public void LoadExteriorUsesCarBinToLoadInteriorAndStockOnly()
    {
        var zipPath = Path.Combine(_tempDir, "TEST_CAR_26.zip");
        var modelBytes = BuildTinyModelBin();
        var carbinBytes = BuildSyntheticCarBin(Matrix4x4.CreateTranslation(-0.88f, 0.16f, 1.35f));

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "TEST_CAR_26.carbin", carbinBytes);
            WriteEntry(zip, "Scene/Exterior/Platform/body_a.modelbin", modelBytes);
            WriteEntry(zip, "Scene/Interior/Seats/seatL_a.modelbin", modelBytes);
            WriteEntry(zip, "Scene/Exterior/BumperF/bumperF_a.modelbin", modelBytes);
            WriteEntry(zip, "Scene/Exterior/Trunk/wing_race.modelbin", modelBytes);
        }

        var scene = CarArchiveReader.LoadExterior(zipPath, includeAllExterior: true, includeWheels: true, includeInterior: true);
        Assert.Contains(scene.Parts, p => p.SourceName.EndsWith("body_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(scene.Parts, p => p.SourceName.EndsWith("seatL_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(scene.Parts, p => p.SourceName.EndsWith("bumperF_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scene.Parts, p => p.SourceName.EndsWith("wing_race.modelbin", StringComparison.OrdinalIgnoreCase));

        var seat = scene.Parts.First(p => p.SourceName.EndsWith("seatL_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.All(seat.SubMeshes, m => Assert.Equal(MaterialRole.Interior, m.MaterialRole));
    }

    [Fact]
    public void IsolatesMultiBodyKitVariantsWithoutMixingStockAndWidebodyParts()
    {
        var bytes = BuildMultiBodyCarBin();
        Assert.True(CarBinParser.TryParse(bytes, out var doc));
        Assert.NotNull(doc);

        var variants = doc.GetBodyVariants();
        Assert.Equal(2, variants.Count);
        Assert.Equal("原厂车身", variants[0].Label);
        Assert.Equal("宽体套件", variants[1].Label);

        var stockModels = doc.GetModelsForBodyVariant(0).Select(x => Path.GetFileName(x.Model.Path)).ToList();
        Assert.Contains("body_a.modelbin", stockModels, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("bumperf_a.modelbin", stockModels, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("wing_common.modelbin", stockModels, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("body_c.modelbin", stockModels, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("bumperf_c.modelbin", stockModels, StringComparer.OrdinalIgnoreCase);

        var wideModels = doc.GetModelsForBodyVariant(1).Select(x => Path.GetFileName(x.Model.Path)).ToList();
        Assert.Contains("body_c.modelbin", wideModels, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("bumperf_c.modelbin", wideModels, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("wing_common.modelbin", wideModels, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("body_a.modelbin", wideModels, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("bumperf_a.modelbin", wideModels, StringComparer.OrdinalIgnoreCase);
    }

    private static byte[] BuildMultiBodyCarBin()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        bw.Write((ushort)7);
        bw.Write(new byte[16]);
        bw.Write(new byte[5]);
        WriteStr(bw, "multi_body_car");
        WriteStr(bw, @"game:\media\cars\multi\scene\multi_skeleton.modelbin");
        bw.Write((ushort)0x007F);
        bw.Write(0u); // ChunkA empty

        // ChunkB: PartType 2 (CarBody), PartType 34 (FrontBumper), PartType 38 (Common Wing)
        bw.Write(3u);

        // PartType 2: 2 bodies (UpgradeId 4144000 stock, 4144100 widebody)
        bw.Write((ushort)3); bw.Write(2u);
        bw.Write(2u);
        WriteUpgrade(bw, level: 0, isStock: true, id: 4144000u, carBodyId: uint.MaxValue, parentIsStock: true);
        WriteUpgrade(bw, level: 1, isStock: false, id: 4144100u, carBodyId: uint.MaxValue, parentIsStock: true);
        bw.Write(2u);
        bw.Write(1u); bw.Write(4144000u);
        WriteModel(bw, @"game:\media\cars\multi\scene\exterior\platform\body_a.modelbin", Matrix4x4.Identity, "<root>", 0, "Body", @"");
        bw.Write(1u); bw.Write(4144100u);
        WriteModel(bw, @"game:\media\cars\multi\scene\exterior\platform\body_c.modelbin", Matrix4x4.Identity, "<root>", 0, "Body", @"");

        // PartType 34: FrontBumper (CarBodyId 4144000/4144001 vs UpgradeId 4144000/4144100 — intentionally different IDs!)
        bw.Write((ushort)3); bw.Write(34u);
        bw.Write(2u);
        WriteUpgrade(bw, level: 0, isStock: true, id: 4144000u, carBodyId: 4144000u, parentIsStock: true);
        WriteUpgrade(bw, level: 3, isStock: true, id: 4144100u, carBodyId: 4144001u, parentIsStock: false);
        bw.Write(2u);
        bw.Write(1u); bw.Write(4144000u);
        WriteModel(bw, @"game:\media\cars\multi\scene\exterior\bumperf\bumperf_a.modelbin", Matrix4x4.Identity, "<root>", 0, "BumperF", @"");
        bw.Write(1u); bw.Write(4144100u);
        WriteModel(bw, @"game:\media\cars\multi\scene\exterior\bumperf\bumperf_c.modelbin", Matrix4x4.Identity, "<root>", 0, "BumperF", @"");

        // PartType 38: Body-independent common wing
        bw.Write((ushort)3); bw.Write(38u);
        bw.Write(1u);
        WriteUpgrade(bw, level: 0, isStock: true, id: 900u, carBodyId: uint.MaxValue, parentIsStock: true);
        bw.Write(1u);
        bw.Write(1u); bw.Write(900u);
        WriteModel(bw, @"game:\media\cars\multi\scene\exterior\wing\wing_common.modelbin", Matrix4x4.Identity, "<root>", 0, "Wing", @"");

        return ms.ToArray();
    }

    [Theory]
    [InlineData("spindleLF", "LF")]
    [InlineData("spindleRF", "RF")]
    [InlineData("spindleLM", "LM")]
    [InlineData("spindleRM", "RM")]
    [InlineData("spindleLR", "LR")]
    [InlineData("spindleRR", "RR")]
    public void ExtractsSixBySixWheelCornerTokens(string boneName, string expectedCorner)
    {
        Assert.Equal(expectedCorner, CarArchiveReader.ExtractCornerToken(boneName));
    }

    private static void WriteEntry(ZipArchive zip, string path, byte[] data)
    {
        var e = zip.CreateEntry(path);
        using var s = e.Open();
        s.Write(data);
    }

    private static byte[] BuildSyntheticCarBin(Matrix4x4 wheelMatrix)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        bw.Write((ushort)7); // rootType = 7 (FH6)
        bw.Write(new byte[16]); // guid
        bw.Write(new byte[5]);  // unk5
        WriteStr(bw, "test_car");
        WriteStr(bw, @"game:\media\cars\test_car\scene\test_car_skeleton.modelbin");
        bw.Write((ushort)0x007F); // lodFlags

        // ChunkA count = 3
        bw.Write(3u);

        // PartType 2: body_a + seatL_a
        bw.Write((byte)2); bw.Write((ushort)2); bw.Write(2u);
        bw.Write(2u);
        WriteModel(bw, @"game:\media\cars\test_car\scene\exterior\platform\body_a.modelbin", Matrix4x4.Identity, "<root>", 0, "Body", @"");
        WriteModel(bw, @"game:\media\cars\test_car\scene\interior\seats\seatl_a.modelbin", Matrix4x4.Identity, "<root>", 0, "Seats", @"");
        WriteBBox(bw, new Vector3(-1, 0, -2), new Vector3(1, 1.2f, 2));

        // PartType 4: rotorLF
        bw.Write((byte)2); bw.Write((ushort)2); bw.Write(4u);
        bw.Write(1u);
        WriteModel(bw, @"game:\media\cars\test_car\scene\_library\scene\brakes\rotors\rotorlf.modelbin", Matrix4x4.CreateTranslation(-0.78f, 0.16f, 1.35f), "spindleLF", 8, "Brakes", @"game:\detail.swatchbin");
        WriteBBox(bw, new Vector3(-0.05f, -0.2f, -0.2f), new Vector3(0.05f, 0.2f, 0.2f));

        // PartType 43: wheelLF
        bw.Write((byte)2); bw.Write((ushort)2); bw.Write(43u);
        bw.Write(1u);
        WriteModel(bw, @"game:\media\cars\test_car\scene\_library\scene\wheels\test_wheellf.modelbin", wheelMatrix, "spindleLF", 8, "Wheels", @"");
        WriteBBox(bw, new Vector3(0, -0.14f, -0.14f), new Vector3(1, 0.14f, 0.14f));

        // ChunkB count = 1 (upgradable bumper/wing)
        bw.Write(1u);
        bw.Write((ushort)3); bw.Write(34u);
        bw.Write(2u); // 2 upgrades
        WriteUpgrade(bw, level: 0, isStock: true, id: 100u);
        WriteUpgrade(bw, level: 3, isStock: false, id: 101u);

        bw.Write(2u); // 2 shared models
        bw.Write(1u); bw.Write(100u);
        WriteModel(bw, @"game:\media\cars\test_car\scene\exterior\bumperf\bumperf_a.modelbin", Matrix4x4.Identity, "<root>", 0, "BumperF", @"");
        bw.Write(1u); bw.Write(101u);
        WriteModel(bw, @"game:\media\cars\test_car\scene\exterior\trunk\wing_race.modelbin", Matrix4x4.Identity, "<root>", 0, "Wing", @"");

        return ms.ToArray();
    }

    private static void WriteUpgrade(BinaryWriter bw, byte level, bool isStock, uint id, uint carBodyId = 100u, bool parentIsStock = true)
    {
        bw.Write((ushort)3);
        bw.Write(level);
        bw.Write((byte)(isStock ? 1 : 0));
        bw.Write(id);
        bw.Write(carBodyId); // carBodyId
        bw.Write((byte)(parentIsStock ? 1 : 0)); // parentIsStock
        WriteBBox(bw, new Vector3(-1, 0, -2), new Vector3(1, 1, 2));
    }

    private static void WriteModel(BinaryWriter bw, string path, Matrix4x4 m, string boneName, ushort boneIdx, string partName, string detailSwatch)
    {
        bw.Write((ushort)21); // mType 21 (FH6)
        WriteStr(bw, path);
        bw.Write(m.M11); bw.Write(m.M12); bw.Write(m.M13); bw.Write(m.M14);
        bw.Write(m.M21); bw.Write(m.M22); bw.Write(m.M23); bw.Write(m.M24);
        bw.Write(m.M31); bw.Write(m.M32); bw.Write(m.M33); bw.Write(m.M34);
        bw.Write(m.M41); bw.Write(m.M42); bw.Write(m.M43); bw.Write(m.M44);
        bw.Write((ushort)0x007F); // lodMask (includes LOD0 bit 0x02)
        WriteStr(bw, boneName);
        bw.Write(boneIdx);
        bw.Write((byte)0); // snap
        bw.Write(0u); // boneNumber
        bw.Write(0u); // matCount
        bw.Write(0u); // texCount
        bw.Write((byte)0); // hasHash
        bw.Write(-1f); // unk3
        bw.Write(0u); // swatchCount
        bw.Write(new byte[19]); // render properties
        WriteStr(bw, partName);
        bw.Write(new byte[16]); // guid
        bw.Write(new byte[20]); // drop settings
        bw.Write(0u); // unk6
        bw.Write(0u); // guidRefCount
        bw.Write(new byte[9]); // mType 21 trailing flags
        WriteStr(bw, detailSwatch);
    }

    private static void WriteBBox(BinaryWriter bw, Vector3 min, Vector3 max)
    {
        bw.Write(min.X); bw.Write(min.Y); bw.Write(min.Z); bw.Write(0f);
        bw.Write(max.X); bw.Write(max.Y); bw.Write(max.Z); bw.Write(0f);
    }

    private static void WriteStr(BinaryWriter bw, string s)
    {
        var bytes = Encoding.ASCII.GetBytes(s);
        bw.Write((uint)bytes.Length);
        bw.Write(bytes);
    }

    private static byte[] BuildTinyModelBin()
    {
        var matData = new byte[4];
        var vlayMs = new MemoryStream();
        using (var bw = new BinaryWriter(vlayMs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write((ushort)1);
            bw.Write(8u); bw.Write(Encoding.ASCII.GetBytes("POSITION"));
            bw.Write((ushort)1);
            bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(0u); bw.Write(13u); bw.Write(uint.MaxValue); bw.Write(0u);
        }
        var vlayData = vlayMs.ToArray();

        var vbPayload = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(vbPayload.AsSpan(0), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(vbPayload.AsSpan(8), 32767);
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(vbPayload.AsSpan(18), 32767);
        var vbData = WrapBuf(vbPayload, 3, 8, 0);

        var ibPayload = new byte[6];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(0), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(2), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(4), 2);
        var ibData = WrapBuf(ibPayload, 3, 2, 57);

        var meshMs = new MemoryStream();
        using (var bw = new BinaryWriter(meshMs, Encoding.ASCII, leaveOpen: true))
        {
            var hdr = new byte[0x3E];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x2A), 3);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x2E), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x36), 3);
            bw.Write(hdr);
            bw.Write(0u); bw.Write(1u);
            bw.Write(0u); bw.Write(0u); bw.Write(8u); bw.Write(0u); bw.Write(0u);
            for (var u = 0; u < 5; u++) { bw.Write(0f); bw.Write(1f); bw.Write(0f); bw.Write(1f); }
            bw.Write(1f); bw.Write(1f); bw.Write(1f); bw.Write(0f);
            bw.Write(0f); bw.Write(0f); bw.Write(0f); bw.Write(0f);
        }

        var blobs = new[]
        {
            ("ItaM", (byte)1, (byte)0, matData),
            ("hseM", (byte)1, (byte)12, meshMs.ToArray()),
            ("BdnI", (byte)1, (byte)0, ibData),
            ("yaLV", (byte)1, (byte)1, vlayData),
            ("BreV", (byte)1, (byte)1, vbData),
        };

        var headerSize = (uint)(20 + blobs.Length * 24);
        var ms = new MemoryStream();
        ms.Write(new byte[headerSize]);
        var offs = new (uint Off, uint Sz)[blobs.Length];
        for (var i = 0; i < blobs.Length; i++)
        {
            var o = (uint)ms.Position;
            ms.Write(blobs[i].Item4);
            offs[i] = (o, (uint)blobs[i].Item4.Length);
        }

        var res = ms.ToArray();
        "burG"u8.CopyTo(res);
        res[4] = 1; res[5] = 1;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(8), headerSize);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(12), (uint)res.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(16), (uint)blobs.Length);

        for (var i = 0; i < blobs.Length; i++)
        {
            var o = 20 + i * 24;
            Encoding.ASCII.GetBytes(blobs[i].Item1).CopyTo(res, o);
            res[o + 4] = blobs[i].Item2;
            res[o + 5] = blobs[i].Item3;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(o + 8), headerSize);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(o + 12), offs[i].Off);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(o + 16), offs[i].Sz);
        }

        return res;
    }

    private static byte[] WrapBuf(byte[] payload, uint count, ushort stride, uint dxgi)
    {
        var buf = new byte[16 + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), count);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)payload.Length);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(8), stride);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(12), dxgi);
        payload.CopyTo(buf, 16);
        return buf;
    }
}
