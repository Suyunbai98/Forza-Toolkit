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
    [InlineData("caliper_paint_front", MaterialRole.BrakeCaliper)]
    [InlineData("tread", MaterialRole.Tire)]
    [InlineData("scaling_text", MaterialRole.Tire)]
    [InlineData("hub", MaterialRole.Rim)]
    [InlineData("lip", MaterialRole.RimLip)]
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

    [Fact]
    public void ParseMaterialsExtractsRmaoNormalOpacAndMtprTintColor()
    {
        // 构造含 MTPR (03 04 B6 46 A9 53 + 22B + float4 linear red) 与 mfr_partsbrands _opac_ 路径的 MatI。
        var ms = new MemoryStream();
        ms.Write(new byte[] { 0x03, 0x04, 0xB6, 0x46, 0xA9, 0x53 });
        ms.Write(new byte[22]);
        Span<byte> f = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(f, 0.965f); ms.Write(f); // linR -> sRGB ~0xFB
        BinaryPrimitives.WriteSingleLittleEndian(f, 0.003f); ms.Write(f); // linG -> sRGB ~0x0A
        BinaryPrimitives.WriteSingleLittleEndian(f, 0.003f); ms.Write(f); // linB -> sRGB ~0x0A
        BinaryPrimitives.WriteSingleLittleEndian(f, 1.0f); ms.Write(f);

        var tint = ModelBinParser.TryExtractMtprTintRgb(ms.ToArray());
        Assert.NotNull(tint);
        var tr = (byte)((tint!.Value >> 16) & 0xFF);
        var tg = (byte)((tint.Value >> 8) & 0xFF);
        var tb = (byte)(tint.Value & 0xFF);
        Assert.InRange(tr, 245, 255);
        Assert.InRange(tg, 0, 20);
        Assert.InRange(tb, 0, 20);

        // 验证包含 mfr_partsbrands _opac_ 的显式徽标材质可完整提取 RMAO/Normal/Opac 与 MTPR 色值，且 screws 被排除
        var matText =
            @"mfr_badge_ch1 " +
            @"\Media\cars\_library\textures\_fmnext\screws\swatches\rivet_001_basecoloralpha_abc.swatchbin " +
            @"\Media\cars\_library\textures\_fmnext\mfr_partsbrands\swatches\ozracing_001_opac_123.swatchbin " +
            @"\Media\cars\_library\textures\_fmnext\mfr_partsbrands\swatches\ozracing_001_rmao_456.swatchbin " +
            @"\Media\cars\_library\textures\_fmnext\mfr_partsbrands\swatches\ozracing_001_nrml_789.swatchbin ";
        var matBytes = Encoding.ASCII.GetBytes(matText).Concat(ms.ToArray()).ToArray();
        var modelBin = BuildSingleMatModelBin("wheel_badge", matBytes);
        var parsed = ModelBinParser.Parse(modelBin, "test_badge.modelbin", lod0Only: true);
        var mat = Assert.Single(parsed.Materials);
        Assert.Equal(MaterialRole.Badge, mat.Role);
        Assert.Null(mat.BadgeTextureName); // screws 必须被排除
        Assert.Equal("ozracing_001_opac_123.swatchbin", mat.BadgeAlphaTextureName);
        Assert.Contains("mfr_partsbrands/swatches/ozracing_001_rmao_456.swatchbin", mat.BadgeRmaoTexturePath);
        Assert.Contains("mfr_partsbrands/swatches/ozracing_001_nrml_789.swatchbin", mat.BadgeNormalTexturePath);
        Assert.NotNull(mat.BadgeTintRgb);

        // 车身车漆与涂装材质始终优先受保护，即使 MatI 含 mfr_badge 字符串也不得被误覆写为 Badge
        var protectedPaintBin = BuildSingleMatModelBin("carpaint_primary", matBytes);
        var protectedPaintParsed = ModelBinParser.Parse(protectedPaintBin, "test_bodypaint.modelbin", lod0Only: true);
        var protectedMat = Assert.Single(protectedPaintParsed.Materials);
        Assert.Equal(MaterialRole.BodyPaint, protectedMat.Role);
    }

    [Fact]
    public void ParseMaterialsRefinesPaintAndWindowGlassRolesByAuthoritativeMaterialBinShader()
    {
        Assert.Equal(MaterialRole.BodyPaint, ModelBinParser.ClassifyMaterial("car_paint"));
        Assert.Equal(MaterialRole.BodyPaint, ModelBinParser.ClassifyMaterial("Car_Paint"));

        // 类似 FER_F40_87 body_a 的材质名 backfacinggeo / polarsilver / bumperF_a_LODS0，
        // 只要 MatI 着色器为 carPaint.materialbin，就必须权威归类为 BodyPaint 以完整承接车身涂装。
        var primaryPaintMat = Encoding.ASCII.GetBytes(@"\Media\cars\_library\materials\_FMNext\CarPaint_Default\carPaint.materialbin");
        foreach (var misleadingName in new[] { "backfacinggeo", "polarsilver", "bumperF_a_LODS0", "ID07_chrome", "paint" })
        {
            var parsed = ModelBinParser.Parse(BuildSingleMatModelBin(misleadingName, primaryPaintMat), "body_a.modelbin", lod0Only: true);
            Assert.Equal(MaterialRole.BodyPaint, Assert.Single(parsed.Materials).Role);
        }

        // 第二漆组 carpaint_secondary.materialbin：外观件（如硬顶 roof_a）归类为 BodyPaint，但机械悬架件保持原分类。
        var secondaryPaintMat = Encoding.ASCII.GetBytes(@"\Media\cars\_library\materials\_fmnext\carpaint_default\carpaint_secondary.materialbin");
        var roofParsed = ModelBinParser.Parse(BuildSingleMatModelBin("blkplastic_sgl", secondaryPaintMat), "roof_a.modelbin", lod0Only: true);
        Assert.Equal(MaterialRole.BodyPaint, Assert.Single(roofParsed.Materials).Role);

        var suspParsed = ModelBinParser.Parse(BuildSingleMatModelBin("metal_anodized", secondaryPaintMat), "suspension_a.modelbin", lod0Only: true);
        Assert.Equal(MaterialRole.Other, Assert.Single(suspParsed.Materials).Role);

        // 车窗玻璃着色器：修复 Material__221 / clr_gls 等非标准命名导致的车窗涂装缺失。
        var sideGlassMat = Encoding.ASCII.GetBytes(@"\Media\cars\_library\materials\_fmnext\glass\glass_window_side.materialbin");
        var sideGlassParsed = ModelBinParser.Parse(BuildSingleMatModelBin("Material__221", sideGlassMat), "glassRF_a.modelbin", lod0Only: true);
        Assert.Equal(MaterialRole.Glass, Assert.Single(sideGlassParsed.Materials).Role);

        var windshieldMat = Encoding.ASCII.GetBytes(@"\Media\cars\_library\materials\_fmnext\glass\glass_windshield.materialbin");
        var windshieldParsed = ModelBinParser.Parse(BuildSingleMatModelBin("clr_gls", windshieldMat), "glassF_a.modelbin", lod0Only: true);
        Assert.Equal(MaterialRole.Glass, Assert.Single(windshieldParsed.Materials).Role);
    }

    [Fact]
    public void CompositeBadgeBgraSynthesizesTwoToneEmblemFromFlatBaseRmaoAndTint()
    {
        // 2x2 纯白底图 (R=245,G=245,B=245,A=255)
        var whiteBase = new FH6Manager.Core.Thumbnails.DecodedTexture(2, 2, [
            245, 245, 245, 255,  245, 245, 245, 255,
            245, 245, 245, 255,  245, 245, 245, 255,
        ]);
        // 2x2 RMAO: 左上金属(G=255), 其余底板(G=0)
        var rmao = new FH6Manager.Core.Thumbnails.DecodedTexture(2, 2, [
            255, 255, 53, 255,   255, 0, 200, 255,
            255, 0, 200, 255,    255, 0, 200, 255,
        ]);
        // 2x2 A通道遮罩（R 恒为 0，A 在右下角为 0）
        var alphaA = new FH6Manager.Core.Thumbnails.DecodedTexture(2, 2, [
            0, 0, 0, 255,   0, 0, 0, 255,
            0, 0, 0, 255,   0, 0, 0, 0,
        ]);

        var bgra = CarArchiveReader.CompositeBadgeBgra(whiteBase, alphaA, rmao, normalTex: null, tintRgb: 0xFB0A0A, out var w, out var h);
        Assert.NotNull(bgra);
        Assert.Equal(2, w);
        Assert.Equal(2, h);
        // 左上：金属银前景
        Assert.InRange(bgra![2], 230, 255);
        Assert.InRange(bgra[1], 230, 255);
        Assert.InRange(bgra[0], 230, 255);
        Assert.Equal(255, bgra[3]);
        // 右上：Type R 红底板
        Assert.InRange(bgra[4 + 2], 220, 255);
        Assert.InRange(bgra[4 + 1], 0, 30);
        Assert.InRange(bgra[4 + 0], 0, 30);
        Assert.Equal(255, bgra[4 + 3]);
        // 右下：A 通道自适应裁切透明
        Assert.Equal(0, bgra[12 + 3]);

        // 完整彩标不被破坏
        var colorBase = new FH6Manager.Core.Thumbnails.DecodedTexture(2, 1, [
            0, 0, 255, 255,   0, 255, 0, 255,
        ]);
        var colorOut = CarArchiveReader.CompositeBadgeBgra(colorBase, alphaTex: null, rmao, normalTex: null, tintRgb: 0x112233, out _, out _);
        Assert.NotNull(colorOut);
        Assert.Equal(255, colorOut![2]);
        Assert.Equal(0, colorOut[1]);
        Assert.Equal(0, colorOut[0]);
    }

    [Fact]
    public void ExportGlbFallsBackToNonDegenerateUvChannelForBadgeMeshes()
    {
        var verts = new[]
        {
            new DecodedVertex(new Vector3(0, 0, 0), Vector3.UnitZ, [new Vector2(0.5f, 0.5f), new Vector2(0.1f, 0.2f)]),
            new DecodedVertex(new Vector3(1, 0, 0), Vector3.UnitZ, [new Vector2(0.5f, 0.5f), new Vector2(0.9f, 0.2f)]),
            new DecodedVertex(new Vector3(0, 1, 0), Vector3.UnitZ, [new Vector2(0.5f, 0.5f), new Vector2(0.1f, 0.8f)]),
        };
        var sm = new ParsedSubMesh
        {
            Name = "wheel_emblem",
            MaterialId = 0,
            MaterialName = "wheel_emblem",
            MaterialRole = MaterialRole.Badge,
            LodStart = 0,
            LodEnd = 255,
            UvChannelCount = 2,
            Vertices = verts,
            Indices = [0, 1, 2],
        };
        var scene = new CarSceneModel
        {
            Slug = "uv_fallback_test",
            ZipPath = "fake.zip",
            Parts = [new ParsedModelBin { SourceName = "wheel", GrubVersion = "1.1", ChunkVersions = new Dictionary<string, string>(), Materials = [], SubMeshes = [sm] }],
            Masks = null,
            LoadElapsedMs = 0,
        };

        var tmp = Path.Combine(Path.GetTempPath(), $"fh6_uv_{Guid.NewGuid():N}.glb");
        try
        {
            MeshExporters.ExportGlb(scene, tmp, primaryUvChannel: 0, liveryUvChannel: 1);
            var glb = File.ReadAllBytes(tmp);
            var jsonLen = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12, 4));
            var json = Encoding.UTF8.GetString(glb, 20, jsonLen);
            var binStart = 20 + jsonLen + 8;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var uv0AccIdx = doc.RootElement.GetProperty("meshes")[0].GetProperty("primitives")[0].GetProperty("attributes").GetProperty("TEXCOORD_0").GetInt32();
            var acc = doc.RootElement.GetProperty("accessors")[uv0AccIdx];
            var bv = doc.RootElement.GetProperty("bufferViews")[acc.GetProperty("bufferView").GetInt32()];
            var off = binStart + bv.GetProperty("byteOffset").GetInt32();
            var u0 = BinaryPrimitives.ReadSingleLittleEndian(glb.AsSpan(off, 4));
            var v0 = BinaryPrimitives.ReadSingleLittleEndian(glb.AsSpan(off + 4, 4));
            var u1 = BinaryPrimitives.ReadSingleLittleEndian(glb.AsSpan(off + 8, 4));
            Assert.InRange(u0, 0.09f, 0.11f);
            Assert.InRange(v0, 0.19f, 0.21f);
            Assert.InRange(u1, 0.89f, 0.91f);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static byte[] BuildSingleMatModelBin(string matName, byte[] matPayload)
    {
        var nameBytes = Encoding.ASCII.GetBytes(matName + "\0");
        var headerSize = (uint)(20 + 24);
        var metaOffset = headerSize;
        var metaSize = 8u;
        var nameOffset = metaOffset + metaSize;
        var dataOffset = nameOffset + (uint)nameBytes.Length;
        var total = dataOffset + (uint)matPayload.Length;

        var result = new byte[total];
        "burG"u8.CopyTo(result);
        result[4] = 1; result[5] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), total);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), 1);

        Encoding.ASCII.GetBytes("ItaM").CopyTo(result, 20);
        result[24] = 1; result[25] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(28), metaOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(32), dataOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(36), (uint)matPayload.Length);

        Encoding.ASCII.GetBytes("emaN").CopyTo(result, (int)metaOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan((int)metaOffset + 4), (ushort)(nameBytes.Length << 4));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan((int)metaOffset + 6), (ushort)(nameOffset - metaOffset));

        nameBytes.CopyTo(result, (int)nameOffset);
        matPayload.CopyTo(result, (int)dataOffset);
        return result;
    }

    [Fact]
    public void RefineRoleByShaderPrioritizesPrimaryOverSecondaryAndExcludesBadgeGrille()
    {
        // 多 .materialbin：secondary 出现在前、primary 出现在后 → 应优先判定为 BodyPaint
        var multiPayload = Encoding.ASCII.GetBytes(
            "shaders\\carpaint_secondary.materialbin\0shaders\\carpaint.materialbin\0");
        var multi = ModelBinParser.Parse(BuildSingleMatModelBin("custom_part", multiPayload), "body_a.modelbin");
        Assert.Equal(MaterialRole.BodyPaint, multi.Materials[0].Role);

        // carpaint_secondary 但材质名为 front_grille / hood_emblem / rear_badge → 排除，不归为 BodyPaint
        var secPayload = Encoding.ASCII.GetBytes("shaders\\carpaint_secondary.materialbin\0");
        var grille = ModelBinParser.Parse(BuildSingleMatModelBin("front_grille_trim", secPayload), "bumper_f.modelbin");
        Assert.NotEqual(MaterialRole.BodyPaint, grille.Materials[0].Role);

        var emblem = ModelBinParser.Parse(BuildSingleMatModelBin("hood_emblem_base", secPayload), "hood_a.modelbin");
        Assert.NotEqual(MaterialRole.BodyPaint, emblem.Materials[0].Role);

        // 正常外板件使用 carpaint_secondary → 归为 BodyPaint
        var roof = ModelBinParser.Parse(BuildSingleMatModelBin("roof_panel", secPayload), "body_a.modelbin");
        Assert.Equal(MaterialRole.BodyPaint, roof.Materials[0].Role);
    }

    [Fact]
    public void ParseHandlesInvalidIndexStrideSafelyWithoutCrash()
    {
        var modelBin = BuildMinimalTriangleModelBin();
        // 把 IndB blob 里的 stride 字段（offset +8）篡改为 1（非法 stride）
        var indbTag = Encoding.ASCII.GetBytes("BdnI");
        var blobOff = modelBin.AsSpan().IndexOf(indbTag);
        Assert.True(blobOff >= 20);
        var dataOff = (int)BinaryPrimitives.ReadUInt32LittleEndian(modelBin.AsSpan(blobOff + 12, 4));
        BinaryPrimitives.WriteUInt16LittleEndian(modelBin.AsSpan(dataOff + 8, 2), 1);

        var parsed = ModelBinParser.Parse(modelBin, "bad_stride.modelbin");
        Assert.Empty(parsed.SubMeshes);
    }

    [Fact]
    public void ExportGlbRejectsNegativeUvAndEmptySceneAndSetsGlassBlendMode()
    {
        var emptyScene = new CarSceneModel
        {
            Slug = "empty",
            ZipPath = "empty.zip",
            Masks = null,
            LoadElapsedMs = 0,
            Parts = [],
        };

        var tmp = Path.Combine(Path.GetTempPath(), $"fh6_glb_c2_{Guid.NewGuid():N}.glb");
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => MeshExporters.ExportGlb(emptyScene, tmp, primaryUvChannel: -1));
            Assert.Throws<InvalidOperationException>(() => MeshExporters.ExportGlb(emptyScene, tmp));

            var glassScene = new CarSceneModel
            {
                Slug = "glass_test",
                ZipPath = "glass_test.zip",
                Masks = null,
                LoadElapsedMs = 0,
                Parts =
                [
                    new ParsedModelBin
                    {
                        SourceName = "glass.modelbin",
                        GrubVersion = "1.1",
                        ChunkVersions = new Dictionary<string, string>(),
                        Materials = [],
                        SubMeshes =
                        [
                            new ParsedSubMesh
                            {
                                Name = "windshield",
                                MaterialId = 0,
                                MaterialName = "glass_windshield",
                                MaterialRole = MaterialRole.Glass,
                                LodStart = 0,
                                LodEnd = 0,
                                UvChannelCount = 1,
                                Vertices =
                                [
                                    new DecodedVertex(new Vector3(0, 0, 0), Vector3.UnitY, [Vector2.Zero]),
                                    new DecodedVertex(new Vector3(1, 0, 0), Vector3.UnitY, [Vector2.UnitX]),
                                    new DecodedVertex(new Vector3(0, 1, 0), Vector3.UnitY, [Vector2.UnitY]),
                                ],
                                Indices = [0, 1, 2],
                            },
                        ],
                    },
                ],
            };

            MeshExporters.ExportGlb(glassScene, tmp);
            var bytes = File.ReadAllBytes(tmp);
            var jsonLen = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4));
            var json = Encoding.UTF8.GetString(bytes, 20, jsonLen);
            Assert.Contains("\"alphaMode\":\"BLEND\"", json);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }
}
