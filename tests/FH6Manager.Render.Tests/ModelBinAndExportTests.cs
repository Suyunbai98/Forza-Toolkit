using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using FH6Manager.Render.Models;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class ModelBinAndExportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "fh6_render_mdl_" + Guid.NewGuid().ToString("N"));

    public ModelBinAndExportTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* 忽略 */ }
    }

    private static byte[] BuildMinimalTriangleModelBin()
    {
        // 构建一个含 MatI + Mesh(v1.12, morphIndexCount=1, baseVertex=-1) + IndB + VLay + VerB 的合成 burG v1.1
        var matData = new byte[4];
        var vlayMs = new MemoryStream();
        using (var bw = new BinaryWriter(vlayMs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write((ushort)2); // 2 semantic names
            bw.Write(8u); bw.Write(Encoding.ASCII.GetBytes("POSITION"));
            bw.Write(8u); bw.Write(Encoding.ASCII.GetBytes("TEXCOORD"));
            bw.Write((ushort)2); // 2 elements
            // POSITION: R16G16B16A16_SNORM (13), slot 0, offset 0
            bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(0u); bw.Write(13u); bw.Write(uint.MaxValue); bw.Write(0u);
            // TEXCOORD0: R16G16_UNORM (35), slot 0, offset 8
            bw.Write((ushort)1); bw.Write((ushort)0); bw.Write(0u); bw.Write(35u); bw.Write(uint.MaxValue); bw.Write(0u);
        }
        var vlayData = vlayMs.ToArray();

        // 3 vertices (stride = 12B: 8B pos + 4B uv)
        var vbPayload = new byte[3 * 12];
        // v0: (-1, -1, 0), uv (0, 0)
        WriteVtx(vbPayload, 0, -32767, -32767, 0, 0, 0);
        // v1: (1, -1, 0), uv (1, 0)
        WriteVtx(vbPayload, 12, 32767, -32767, 0, 65535, 0);
        // v2: (0, 1, 0), uv (0.5, 1)
        WriteVtx(vbPayload, 24, 0, 32767, 0, 32767, 65535);
        var vbData = WrapBuffer(vbPayload, count: 3, stride: 12, dxgi: 0);

        // Indices with baseVertex = -1: raw indices [1, 2, 3] -> vertex indices [0, 1, 2]
        var ibPayload = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(4), 3);
        var ibData = WrapBuffer(ibPayload, count: 3, stride: 2, dxgi: 57);

        // Mesh v1.12
        var meshMs = new MemoryStream();
        using (var bw = new BinaryWriter(meshMs, Encoding.ASCII, leaveOpen: true))
        {
            var hdr = new byte[0x3E];
            BinaryPrimitives.WriteInt16LittleEndian(hdr.AsSpan(0x00), -1);
            BinaryPrimitives.WriteInt16LittleEndian(hdr.AsSpan(0x02), 0); // matId = 0
            hdr[0x0C] = 0; // lodStart = 0
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x1C), 0); // vlayId = 0
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x22), 0); // startIndex = 0
            BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(0x26), -1); // baseVertex = -1
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x2A), 3); // indexCount = 3
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x2E), 1); // primCount = 1
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x36), 3); // vtxCount = 3
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x3A), 1); // morphIndexCount = 1
            bw.Write(hdr);
            bw.Write(0u); // 1 morph index
            bw.Write(0u); // ibId = 0
            bw.Write(1u); // vbBindCount = 1
            bw.Write(0u); bw.Write(0u); bw.Write(12u); bw.Write(0u); bw.Write(0u); // vbId=0, slot=0, stride=12, off=0
            // Tail: 5 * uvBounds(16B) + posScale(16B) + posTranslate(16B)
            for (var u = 0; u < 5; u++)
            {
                bw.Write(0f); bw.Write(1f); bw.Write(0f); bw.Write(1f);
            }
            bw.Write(2f); bw.Write(3f); bw.Write(1f); bw.Write(0f); // posScale
            bw.Write(1f); bw.Write(0f); bw.Write(5f); bw.Write(0f); // posTranslate
        }
        var meshData = meshMs.ToArray();

        // Assemble burG with 5 blobs (no metadata needed for fallbackId=0, plus Name on MatI)
        var blobs = new[]
        {
            ("ItaM", (byte)1, (byte)0, matData),
            ("hseM", (byte)1, (byte)12, meshData),
            ("BdnI", (byte)1, (byte)0, ibData),
            ("yaLV", (byte)1, (byte)1, vlayData),
            ("BreV", (byte)1, (byte)1, vbData),
        };

        var headerSize = (uint)(20 + blobs.Length * 24);
        var ms = new MemoryStream();
        ms.Write(new byte[headerSize]);
        var blobOffsets = new (uint Off, uint Sz)[blobs.Length];
        for (var i = 0; i < blobs.Length; i++)
        {
            var off = (uint)ms.Position;
            ms.Write(blobs[i].Item4);
            blobOffsets[i] = (off, (uint)blobs[i].Item4.Length);
        }

        var result = ms.ToArray();
        "burG"u8.CopyTo(result);
        result[4] = 1; result[5] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)result.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)blobs.Length);

        for (var i = 0; i < blobs.Length; i++)
        {
            var o = 20 + i * 24;
            Encoding.ASCII.GetBytes(blobs[i].Item1).CopyTo(result, o);
            result[o + 4] = blobs[i].Item2;
            result[o + 5] = blobs[i].Item3;
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(o + 6), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(o + 8), headerSize);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(o + 12), blobOffsets[i].Off);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(o + 16), blobOffsets[i].Sz);
        }

        return result;
    }

    private static byte[] WrapBuffer(byte[] payload, uint count, ushort stride, uint dxgi)
    {
        var outBuf = new byte[16 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(0), count);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(4), (uint)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(outBuf.AsSpan(8), stride);
        BinaryPrimitives.WriteUInt32LittleEndian(outBuf.AsSpan(12), dxgi);
        payload.CopyTo(outBuf, 16);
        return outBuf;
    }

    private static void WriteVtx(byte[] buf, int off, short x, short y, short z, ushort u, ushort v)
    {
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(off), x);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(off + 2), y);
        BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(off + 4), z);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 8), u);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 10), v);
    }

    [Fact]
    public void ParsesSyntheticModelBinAndExportsValidObjAndGlb()
    {
        var model = ModelBinParser.Parse(BuildMinimalTriangleModelBin(), "synthetic.modelbin", lod0Only: true);
        Assert.Single(model.SubMeshes);
        var mesh = model.SubMeshes[0];
        Assert.Equal(3, mesh.Vertices.Length);
        Assert.Equal(1, mesh.TriangleCount);
        Assert.Equal(1, mesh.UvChannelCount);

        // v0 = (-1, -1, 0) * (2, 3, 1) + (1, 0, 5) = (-1, -3, 5)
        Assert.InRange(mesh.Vertices[0].Position.X, -1.01f, -0.99f);
        Assert.InRange(mesh.Vertices[0].Position.Y, -3.01f, -2.99f);
        Assert.InRange(mesh.Vertices[0].Position.Z, 4.99f, 5.01f);

        var scene = new CarSceneModel
        {
            Slug = "SYNTH_01",
            ZipPath = "synth.zip",
            Parts = [model],
            Masks = null,
            LoadElapsedMs = 1,
        };

        var objPath = Path.Combine(_tempDir, "out.obj");
        MeshExporters.ExportObj(scene, objPath);
        var objText = File.ReadAllText(objPath);
        // 导出为右手系：X 取反，三角形绕序翻转为 (1, 3, 2)
        Assert.Contains("v 1.000000 -3.000000 5.000000", objText);
        Assert.Contains("f 1/1/1 3/3/3 2/2/2", objText);

        var glbPath = Path.Combine(_tempDir, "out.glb");
        MeshExporters.ExportGlb(scene, glbPath);
        var glbBytes = File.ReadAllBytes(glbPath);
        Assert.Equal(0x46546C67u, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(0, 4))); // glTF
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(4, 4))); // v2
        Assert.Equal((uint)glbBytes.Length, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(8, 4)));
        Assert.Equal(0x4E4F534Au, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(16, 4))); // JSON

        // 验证 GLB 二进制内 X 取反且索引绕序翻转为 [0, 2, 1]
        var jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(12, 4));
        var jsonText = Encoding.UTF8.GetString(glbBytes, 20, (int)jsonLen);
        using var doc = System.Text.Json.JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        var binOffset = 20 + (int)jsonLen + 8;
        var prim = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
        var posAccIdx = prim.GetProperty("attributes").GetProperty("POSITION").GetInt32();
        var idxAccIdx = prim.GetProperty("indices").GetInt32();
        var posAcc = root.GetProperty("accessors")[posAccIdx];
        var posBv = root.GetProperty("bufferViews")[posAcc.GetProperty("bufferView").GetInt32()];
        var posStart = binOffset + posBv.GetProperty("byteOffset").GetInt32();
        var v0x = BinaryPrimitives.ReadSingleLittleEndian(glbBytes.AsSpan(posStart, 4));
        Assert.InRange(v0x, 0.99f, 1.01f); // -(-1) = +1

        var idxAcc = root.GetProperty("accessors")[idxAccIdx];
        var idxBv = root.GetProperty("bufferViews")[idxAcc.GetProperty("bufferView").GetInt32()];
        var idxStart = binOffset + idxBv.GetProperty("byteOffset").GetInt32();
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(idxStart, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(idxStart + 4, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(glbBytes.AsSpan(idxStart + 8, 4)));
    }

    [Fact]
    public void UnpacksUvWithMinAndScaleAndAppliesSkelBoneTransformSkippingShadow()
    {
        var bytes = BuildBoneAndShadowModelBin(
            uvBounds: new Vector4(0.407f, 0.234f, 0.724f, 0.240f),
            parentTrans: new Vector3(10f, 0f, 0f),
            childTrans: new Vector3(-1f, 2f, 3f));

        var model = ModelBinParser.Parse(bytes, "doorLF_a.modelbin", lod0Only: true);
        Assert.Single(model.SubMeshes); // Shadow submesh (matId=-1) must be excluded

        var mesh = model.SubMeshes[0];
        // Base vertex 0 local pos = (0,0,0) -> boneWorld translation (10-1, 2, 3) = (9, 2, 3)
        Assert.InRange(mesh.Vertices[0].Position.X, 8.99f, 9.01f);
        Assert.InRange(mesh.Vertices[0].Position.Y, 1.99f, 2.01f);
        Assert.InRange(mesh.Vertices[0].Position.Z, 2.99f, 3.01f);

        // UV0: (0,0) -> (0.407, 0.724); (1,0) -> (0.641, 0.724); (0.5,1) -> (0.524, 0.964)
        Assert.InRange(mesh.Vertices[0].Uvs[0].X, 0.406f, 0.408f);
        Assert.InRange(mesh.Vertices[0].Uvs[0].Y, 0.723f, 0.725f);
        Assert.InRange(mesh.Vertices[1].Uvs[0].X, 0.640f, 0.642f);
        Assert.InRange(mesh.Vertices[1].Uvs[0].Y, 0.723f, 0.725f);
        Assert.InRange(mesh.Vertices[2].Uvs[0].X, 0.523f, 0.525f);
        Assert.InRange(mesh.Vertices[2].Uvs[0].Y, 0.963f, 0.965f);
    }

    [Theory]
    [InlineData("ID22_gls_windsheild", MaterialRole.Glass)]
    [InlineData("ID23_gls_clear", MaterialRole.Glass)]
    [InlineData("carPaint", MaterialRole.BodyPaint)]
    [InlineData("ID06_carPaint02", MaterialRole.BodyPaint)]
    [InlineData("ID06_painted_metal_smooth", MaterialRole.Trim)]
    [InlineData("caliper_paint_front", MaterialRole.Other)]
    [InlineData("tread", MaterialRole.Tire)]
    [InlineData("scaling_text", MaterialRole.Tire)]
    [InlineData("hub", MaterialRole.Rim)]
    [InlineData("lip", MaterialRole.Rim)]
    [InlineData("ID19_leather_coarse_mgl|steeringwheel_a", MaterialRole.Interior)]
    [InlineData("ID03_stitch_001|steeringwheel_a", MaterialRole.Interior)]
    [InlineData("carbonfiber_flip", MaterialRole.Trim)]
    [InlineData("backfacegeo", MaterialRole.Trim)]
    [InlineData("backface", MaterialRole.Trim)]
    [InlineData("rim", MaterialRole.Rim)]
    public void ClassifiesForzaMaterialsAccurately(string materialName, MaterialRole expected)
    {
        Assert.Equal(expected, ModelBinParser.ClassifyMaterial(materialName));
    }

    [Fact]
    public void ParsesWheelLocatorsWithUnescapedRootBoneName()
    {
        const string xml = """
            <CarLocators Version="2">
              <Locator Version="3">
                <Name value="carLocator_wheelLF"/>
                <SceneTransform value._11="0" value._41="-0.891" value._42="0.236" value._43="1.333" value._44="1"/>
                <AttachToBone BoneName="<root>" Snap="0"/>
              </Locator>
              <Locator Version="3">
                <Name value="carLocator_wheelRR"/>
                <SceneTransform value._11="0" value._41="0.893" value._42="0.233" value._43="-1.359" value._44="1"/>
                <AttachToBone BoneName="<root>" Snap="0"/>
              </Locator>
            </CarLocators>
            """;

        var locs = CarArchiveReader.TryReadWheelLocators(xml);
        Assert.Equal(2, locs.Count);
        Assert.InRange(locs["LF"].X, -0.892f, -0.890f);
        Assert.InRange(locs["LF"].Y, 0.235f, 0.237f);
        Assert.InRange(locs["LF"].Z, 1.332f, 1.334f);
        Assert.InRange(locs["RR"].X, 0.892f, 0.894f);
        Assert.InRange(locs["RR"].Z, -1.360f, -1.358f);
    }

    [Fact]
    public void LoadExteriorIncludesSharedPlatformStockAndSkipsUpgradeVariants()
    {
        var zipPath = Path.Combine(_tempDir, "SUB_BRZ_13.zip");
        var modelBytes = BuildMinimalTriangleModelBin();
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "Scene/_library/Scene/86_FRS_BRZ/Scene/Exterior/Platform/body_a.modelbin", modelBytes);
            WriteZipEntry(zip, "Scene/_library/Scene/86_FRS_BRZ/Scene/Exterior/Platform/body_o.modelbin", modelBytes);
            WriteZipEntry(zip, "Scene/Exterior/Plate/plate_a.modelbin", modelBytes);
        }

        var scene = CarArchiveReader.LoadExterior(zipPath, includeAllExterior: true, includeWheels: false);
        Assert.Equal(2, scene.Parts.Count);
        Assert.Contains(scene.Parts, p => p.SourceName.EndsWith("body_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(scene.Parts, p => p.SourceName.EndsWith("plate_a.modelbin", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(scene.Parts, p => p.SourceName.EndsWith("body_o.modelbin", StringComparison.OrdinalIgnoreCase));
    }

    private static void WriteZipEntry(ZipArchive zip, string path, byte[] data)
    {
        var entry = zip.CreateEntry(path);
        using var s = entry.Open();
        s.Write(data);
    }

    private static byte[] BuildBoneAndShadowModelBin(Vector4 uvBounds, Vector3 parentTrans, Vector3 childTrans)
    {
        var matData = new byte[4];

        // Skel v1.0 with 2 bones: parent (0) -> child (1)
        var skelMs = new MemoryStream();
        using (var bw = new BinaryWriter(skelMs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write((ushort)2);
            WriteSkelBone(bw, "root", -1, Matrix4x4.CreateTranslation(parentTrans));
            WriteSkelBone(bw, "boneDoorLF", 0, Matrix4x4.CreateTranslation(childTrans));
        }
        var skelData = skelMs.ToArray();

        var vlayMs = new MemoryStream();
        using (var bw = new BinaryWriter(vlayMs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write((ushort)2);
            bw.Write(8u); bw.Write(Encoding.ASCII.GetBytes("POSITION"));
            bw.Write(8u); bw.Write(Encoding.ASCII.GetBytes("TEXCOORD"));
            bw.Write((ushort)2);
            bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(0u); bw.Write(13u); bw.Write(uint.MaxValue); bw.Write(0u);
            bw.Write((ushort)1); bw.Write((ushort)0); bw.Write(0u); bw.Write(35u); bw.Write(uint.MaxValue); bw.Write(0u);
        }
        var vlayData = vlayMs.ToArray();

        var vbPayload = new byte[3 * 12];
        WriteVtx(vbPayload, 0, 0, 0, 0, 0, 0);
        WriteVtx(vbPayload, 12, 32767, 0, 0, 65535, 0);
        WriteVtx(vbPayload, 24, 0, 32767, 0, 32767, 65535);
        var vbData = WrapBuffer(vbPayload, count: 3, stride: 12, dxgi: 0);

        var ibPayload = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(0), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(ibPayload.AsSpan(4), 2);
        var ibData = WrapBuffer(ibPayload, count: 3, stride: 2, dxgi: 57);

        byte[] BuildMesh(short matId, short boneIdx)
        {
            var meshMs = new MemoryStream();
            using var bw = new BinaryWriter(meshMs, Encoding.ASCII, leaveOpen: true);
            var hdr = new byte[0x3E];
            BinaryPrimitives.WriteInt16LittleEndian(hdr.AsSpan(0x00), -1);
            BinaryPrimitives.WriteInt16LittleEndian(hdr.AsSpan(0x02), matId);
            BinaryPrimitives.WriteInt16LittleEndian(hdr.AsSpan(0x08), boneIdx);
            hdr[0x0C] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x1C), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x22), 0);
            BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(0x26), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x2A), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x2E), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x36), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.AsSpan(0x3A), 0);
            bw.Write(hdr);
            bw.Write(0u); // ibId
            bw.Write(1u); // vbBindCount
            bw.Write(0u); bw.Write(0u); bw.Write(12u); bw.Write(0u); bw.Write(0u);
            for (var u = 0; u < 5; u++)
            {
                bw.Write(uvBounds.X); bw.Write(uvBounds.Y); bw.Write(uvBounds.Z); bw.Write(uvBounds.W);
            }
            bw.Write(1f); bw.Write(1f); bw.Write(1f); bw.Write(0f); // posScale
            bw.Write(0f); bw.Write(0f); bw.Write(0f); bw.Write(0f); // posTranslate
            return meshMs.ToArray();
        }

        var blobs = new[]
        {
            ("lekS", (byte)1, (byte)0, skelData),
            ("ItaM", (byte)1, (byte)0, matData),
            ("hseM", (byte)1, (byte)12, BuildMesh(matId: 0, boneIdx: 1)),
            ("hseM", (byte)1, (byte)12, BuildMesh(matId: -1, boneIdx: 1)),
            ("BdnI", (byte)1, (byte)0, ibData),
            ("yaLV", (byte)1, (byte)1, vlayData),
            ("BreV", (byte)1, (byte)1, vbData),
        };

        var headerSize = (uint)(20 + blobs.Length * 24);
        var ms = new MemoryStream();
        ms.Write(new byte[headerSize]);
        var blobOffsets = new (uint Off, uint Sz)[blobs.Length];
        for (var i = 0; i < blobs.Length; i++)
        {
            var off = (uint)ms.Position;
            ms.Write(blobs[i].Item4);
            blobOffsets[i] = (off, (uint)blobs[i].Item4.Length);
        }

        var result = ms.ToArray();
        "burG"u8.CopyTo(result);
        result[4] = 1; result[5] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), (uint)result.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)blobs.Length);

        for (var i = 0; i < blobs.Length; i++)
        {
            var o = 20 + i * 24;
            Encoding.ASCII.GetBytes(blobs[i].Item1).CopyTo(result, o);
            result[o + 4] = blobs[i].Item2;
            result[o + 5] = blobs[i].Item3;
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(o + 6), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(o + 8), headerSize);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(o + 12), blobOffsets[i].Off);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(o + 16), blobOffsets[i].Sz);
        }

        return result;
    }

    private static void WriteSkelBone(BinaryWriter bw, string name, short parentIdx, Matrix4x4 m)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        bw.Write((uint)nameBytes.Length);
        bw.Write(nameBytes);
        bw.Write(parentIdx);
        bw.Write((short)-1);
        bw.Write((short)-1);
        bw.Write(m.M11); bw.Write(m.M12); bw.Write(m.M13); bw.Write(m.M14);
        bw.Write(m.M21); bw.Write(m.M22); bw.Write(m.M23); bw.Write(m.M24);
        bw.Write(m.M31); bw.Write(m.M32); bw.Write(m.M33); bw.Write(m.M34);
        bw.Write(m.M41); bw.Write(m.M42); bw.Write(m.M43); bw.Write(m.M44);
    }

    [Fact]
    public async Task CarModelCacheSingleFlightHandlesConcurrentCallsAndCancellation()
    {
        var root = Path.Combine(Path.GetTempPath(), "fh6_mcache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var zipPath = Path.Combine(root, "test_car.zip");
            var modelBin = BuildMinimalTriangleModelBin();

            using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("scene/exterior/test_car_lod0.modelbin");
                using var s = entry.Open();
                s.Write(modelBin);
            }

            var cacheDir = Path.Combine(root, "models");
            var cache = new CarModelCache(cacheDir);

            // 6 个线程同时对同一车型 ZIP 调用 GetOrBuildGlb：单飞锁保证无文件冲突、均返回有效 .glb 且无残留 .tmp-*。
            var barrier = new Barrier(6);
            var tasks = Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
            {
                barrier.SignalAndWait();
                return cache.GetOrBuildGlb("test_car", zipPath, bodyVariantIndex: 0);
            })).ToArray();

            var paths = await Task.WhenAll(tasks);
            Assert.All(paths, p => Assert.Equal(paths[0], p));
            Assert.True(File.Exists(paths[0]));
            Assert.True(new FileInfo(paths[0]).Length > 12);
            Assert.True(File.Exists(paths[0] + ".meta"));
            Assert.Empty(Directory.GetFiles(cacheDir, "*.tmp-*"));

            // 已取消的令牌必须在入口即抛出 OperationCanceledException。
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                cache.GetOrBuildGlb("test_car_cancelled", zipPath, bodyVariantIndex: 0, cancellationToken: cts.Token));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
