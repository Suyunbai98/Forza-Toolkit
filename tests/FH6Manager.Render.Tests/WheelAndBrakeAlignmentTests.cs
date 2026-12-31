using System.Numerics;
using FH6Manager.Render.Discovery;
using FH6Manager.Render.Models;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class WheelAndBrakeAlignmentTests
{
    private static ParsedModelBin MakeBoxModel(string name, float minX, float maxX, float minY, float maxY, float minZ, float maxZ)
    {
        var verts = new[]
        {
            new DecodedVertex(new Vector3(minX, minY, minZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(maxX, minY, minZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(minX, maxY, minZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(maxX, maxY, minZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(minX, minY, maxZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(maxX, minY, maxZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(minX, maxY, maxZ), Vector3.UnitX, []),
            new DecodedVertex(new Vector3(maxX, maxY, maxZ), Vector3.UnitX, []),
        };

        return new ParsedModelBin
        {
            SourceName = name,
            GrubVersion = "1.1",
            ChunkVersions = new Dictionary<string, string>(),
            Materials = [],
            SubMeshes =
            [
                new ParsedSubMesh
                {
                    Name = name,
                    MaterialId = 0,
                    MaterialName = "trim",
                    MaterialRole = MaterialRole.Trim,
                    LodStart = 0,
                    LodEnd = 0,
                    UvChannelCount = 0,
                    Vertices = verts,
                    Indices = [0, 1, 2],
                },
            ],
        };
    }

    [Theory]
    [InlineData(1f, "RF")]
    [InlineData(-1f, "LF")]
    public void CaliperProtrudingBeyondRimSpokesIsClampedInsideOnBothSides(float signX, string corner)
    {
        const float rimOuterAbsX = 0.92f;
        const float tireWidth = 0.30f;
        var wheelCenter = new Vector3(signX * 0.80f, 0.25f, 1.30f);
        var wheel = new CarArchiveReader.AssembledWheelCorner(
            corner,
            SignX: signX,
            Dx: signX * 0.06f,
            Dy: 0f,
            Center: wheelCenter,
            Width: tireWidth,
            RimRadius: 0.25f,
            RimOuterAbsX: rimOuterAbsX);

        // 构造一个外侧突出轮毂外表面 3 cm 的卡钳（outerAbsX = 0.95 > rimOuterAbsX = 0.92）
        var caliper = signX > 0f
            ? MakeBoxModel($"caliper_{corner}", 0.83f, 0.95f, 0.15f, 0.35f, 1.15f, 1.25f)
            : MakeBoxModel($"caliper_{corner}", -0.95f, -0.83f, 0.15f, 0.35f, 1.15f, 1.25f);

        var rotorCenterX = signX * 0.86f;
        var clamped = CarArchiveReader.ClampCaliperInsideRimSpokes(caliper, wheel, rotorCenterX);

        var maxOuterAfter = clamped.SubMeshes
            .SelectMany(m => m.Vertices)
            .Max(v => signX > 0f ? v.Position.X : -v.Position.X);

        var expectedSafeMax = rimOuterAbsX - MathF.Max(0.035f, tireWidth * 0.14f);
        Assert.True(maxOuterAfter <= rimOuterAbsX, $"Caliper still protrudes outside rim: {maxOuterAfter:F4} > {rimOuterAbsX:F4}");
        Assert.InRange(maxOuterAfter, expectedSafeMax - 0.002f, expectedSafeMax + 0.002f);
    }

    [Theory]
    [InlineData(1f, "RF")]
    [InlineData(-1f, "LF")]
    public void CoupledBrakeAssemblyClampsRotorAndCaliperTogetherPreservingAlignment(float signX, string corner)
    {
        const float rimOuterAbsX = 0.913f;
        const float tireWidth = 0.267f;
        var wheel = new CarArchiveReader.AssembledWheelCorner(
            corner,
            SignX: signX,
            Dx: signX * 0.09f,
            Dy: 0f,
            Center: new Vector3(signX * 0.78f, 0.147f, -1.368f),
            Width: tireWidth,
            RimRadius: 0.241f,
            RimOuterAbsX: rimOuterAbsX,
            OriginalCenter: new Vector3(signX * 0.69f, 0.147f, -1.368f));

        // 模拟 Civic Type R 后轮：刹车盘紧贴轮辐外表面 (0.912 vs 0.913)，卡钳夹紧在刹车盘上
        var rotor = signX > 0f
            ? MakeBoxModel("rotor", 0.862f, 0.912f, 0.00f, 0.30f, -1.52f, -1.22f)
            : MakeBoxModel("rotor", -0.912f, -0.862f, 0.00f, 0.30f, -1.52f, -1.22f);
        var caliper = signX > 0f
            ? MakeBoxModel("caliper", 0.829f, 0.941f, 0.15f, 0.33f, -1.55f, -1.40f)
            : MakeBoxModel("caliper", -0.941f, -0.829f, 0.15f, 0.33f, -1.55f, -1.40f);

        var origRotorCtr = signX * 0.887f;
        var origCaliperCtr = signX * 0.885f;
        var origDelta = origCaliperCtr - origRotorCtr;

        var (clampedRotors, clampedCalipers) = CarArchiveReader.ClampBrakeAssemblyInsideRimSpokes([rotor], [caliper], wheel);
        var rVerts = clampedRotors[0].SubMeshes[0].Vertices;
        var cVerts = clampedCalipers[0].SubMeshes[0].Vertices;

        var rOut = rVerts.Max(v => signX * v.Position.X);
        var cOut = cVerts.Max(v => signX * v.Position.X);
        var rCtr = 0.5f * (rVerts.Min(v => v.Position.X) + rVerts.Max(v => v.Position.X));
        var cCtr = 0.5f * (cVerts.Min(v => v.Position.X) + cVerts.Max(v => v.Position.X));

        Assert.True(rOut <= rimOuterAbsX - 0.025f, $"Rotor still flush with rim: {rOut:F4} vs {rimOuterAbsX:F4}");
        Assert.True(cOut <= rimOuterAbsX - 0.035f, $"Caliper still protrudes: {cOut:F4} vs {rimOuterAbsX:F4}");
        Assert.InRange(cCtr - rCtr, origDelta - 0.001f, origDelta + 0.001f);
    }

    [Fact]
    public void DetermineGeometricWheelCornerIgnoresMislabeledBoneName()
    {
        // MAZ_00_MX5Cup_17: CarBin 中 spindleLF 位于 (+0.86, +1.17) 实为右前轮 RF
        var cornerRf = CarArchiveReader.DetermineGeometricWheelCorner(new Vector3(0.86f, 0.18f, 1.17f), 0.01f, false, "spindleLF", "wheellf");
        var cornerLf = CarArchiveReader.DetermineGeometricWheelCorner(new Vector3(-0.86f, 0.18f, 1.17f), 0.01f, false, "spindleLR", "wheellf");
        var cornerLr = CarArchiveReader.DetermineGeometricWheelCorner(new Vector3(-0.865f, 0.18f, -1.15f), 0.01f, false, "spindleRF", "wheellf");
        Assert.Equal("RF", cornerRf);
        Assert.Equal("LF", cornerLf);
        Assert.Equal("LR", cornerLr);
    }

    [Fact]
    public void LocalRealCarsMaintainLevelRideHeightAndCaliperClearance()
    {
        var install = GameInstallLocator.Locate();
        if (install is null || !install.IsReadable) return;

        // 1) FER_SF90Stradale_20：前后轮底面水平齐平且绝不穿进轮拱
        var sf90Zip = Path.Combine(install.CarsDirectory, "FER_SF90Stradale_20.zip");
        if (File.Exists(sf90Zip))
        {
            var scene = CarArchiveReader.LoadExterior(sf90Zip, includeInterior: false);
            var frontTires = scene.Parts.Where(p => p.SourceName is "tire_LF" or "tire_RF").ToList();
            var rearTires = scene.Parts.Where(p => p.SourceName is "tire_LR" or "tire_RR").ToList();
            Assert.NotEmpty(frontTires);
            Assert.NotEmpty(rearTires);

            var frontMinY = frontTires.Min(p => p.SubMeshes.SelectMany(m => m.Vertices).Min(v => v.Position.Y));
            var rearMinY = rearTires.Min(p => p.SubMeshes.SelectMany(m => m.Vertices).Min(v => v.Position.Y));
            var frontMaxY = frontTires.Max(p => p.SubMeshes.SelectMany(m => m.Vertices).Max(v => v.Position.Y));
            var rearMaxY = rearTires.Max(p => p.SubMeshes.SelectMany(m => m.Vertices).Max(v => v.Position.Y));

            Assert.True(MathF.Abs(frontMinY - rearMinY) <= 0.025f,
                $"SF90 front/rear tire bottoms misaligned: front={frontMinY:F4}, rear={rearMinY:F4}");
            // SF90 实测前轮拱顶 ~0.5980m，后轮拱顶 ~0.6144m，必须保留 >= 1cm 间隙不穿模
            Assert.True(frontMaxY <= 0.5980f - 0.01f, $"SF90 front tire penetrates arch: {frontMaxY:F4}");
            Assert.True(rearMaxY <= 0.6144f - 0.01f, $"SF90 rear tire penetrates arch: {rearMaxY:F4}");
        }

        // 2) 此前卡钳/刹车盘穿出轮辐或左右角错配的车型：装配后卡钳与刹车盘均退至轮辐安全边界内侧，且两者保持 X 重叠夹紧
        foreach (var slug in new[]
                 {
                     "HON_CivicTypeR_23", "HON_CivicTypeR_18", "BMW_M4GTS_16", "MCL_F1_93", "MER_A45AMG_13",
                     "DAT_5_240ZRallye_72", "MAZ_00_MX5Cup_17", "POR_911GT3RS_23", "BEN_ContinentalGT_25", "ACU_NSXTypeS_22",
                 })
        {
            var zip = Path.Combine(install.CarsDirectory, slug + ".zip");
            if (!File.Exists(zip)) continue;

            var scene = CarArchiveReader.LoadExterior(zip, includeInterior: false);
            var wheels = scene.Parts.Where(p => p.SourceName.StartsWith("wheel_", StringComparison.OrdinalIgnoreCase)).ToList();
            var rotors = scene.Parts.Where(p => p.SourceName.Contains("rotor", StringComparison.OrdinalIgnoreCase)).ToList();
            var calipers = scene.Parts.Where(p => p.SourceName.Contains("caliper", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.NotEmpty(wheels);
            Assert.NotEmpty(calipers);

            foreach (var part in calipers.Concat(rotors))
            {
                var verts = part.SubMeshes.SelectMany(m => m.Vertices).ToArray();
                if (verts.Length == 0) continue;
                var maxAbsX = verts.Max(v => MathF.Abs(v.Position.X));
                var cx = 0.5f * (verts.Min(v => v.Position.X) + verts.Max(v => v.Position.X));
                var cz = 0.5f * (verts.Min(v => v.Position.Z) + verts.Max(v => v.Position.Z));

                float bestDist = float.MaxValue;
                float matchedWheelMaxAbsX = 0f;
                float matchedWheelSignX = 1f;
                foreach (var w in wheels)
                {
                    var wVerts = w.SubMeshes.SelectMany(m => m.Vertices).ToArray();
                    if (wVerts.Length == 0) continue;
                    var wCx = 0.5f * (wVerts.Min(v => v.Position.X) + wVerts.Max(v => v.Position.X));
                    var wCz = 0.5f * (wVerts.Min(v => v.Position.Z) + wVerts.Max(v => v.Position.Z));
                    var d = (wCx - cx) * (wCx - cx) + (wCz - cz) * (wCz - cz);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        matchedWheelMaxAbsX = wVerts.Max(v => MathF.Abs(v.Position.X));
                        matchedWheelSignX = wCx >= 0f ? 1f : -1f;
                    }
                }

                var isCaliper = part.SourceName.Contains("caliper", StringComparison.OrdinalIgnoreCase);
                var minMargin = isCaliper ? 0.025f : 0.020f;
                Assert.True(cx * matchedWheelSignX > 0f, $"{slug} {part.SourceName} on wrong side of car (cx={cx:F3})");
                Assert.True(maxAbsX <= matchedWheelMaxAbsX - minMargin,
                    $"{slug} {part.SourceName} protrudes: maxAbsX={maxAbsX:F4}, wheelMaxAbsX={matchedWheelMaxAbsX:F4}");
            }
        }

        // 3) 此前前后轮高低不齐或车轮顶入轮拱的车型：确保水平落地且无明显穿模
        foreach (var slug in new[] { "FER_250GTO_64", "BMW_2002Turbo_73", "VW_GolfR_19", "CAD_CTSVSedan_16", "CHE_150UtilitySedan_55" })
        {
            var zip = Path.Combine(install.CarsDirectory, slug + ".zip");
            if (!File.Exists(zip)) continue;

            var scene = CarArchiveReader.LoadExterior(zip, includeInterior: false);
            var frontTires = scene.Parts.Where(p => p.SourceName is "tire_LF" or "tire_RF").ToList();
            var rearTires = scene.Parts.Where(p => p.SourceName is "tire_LR" or "tire_RR").ToList();
            if (frontTires.Count == 0 || rearTires.Count == 0) continue;

            var frontMinY = frontTires.Min(p => p.SubMeshes.SelectMany(m => m.Vertices).Min(v => v.Position.Y));
            var rearMinY = rearTires.Min(p => p.SubMeshes.SelectMany(m => m.Vertices).Min(v => v.Position.Y));
            Assert.True(MathF.Abs(frontMinY - rearMinY) <= 0.028f,
                $"{slug} front/rear tire bottoms misaligned: front={frontMinY:F4}, rear={rearMinY:F4}");
        }
    }

    [Theory]
    [InlineData("wheellip_polish", MaterialRole.RimLip)]
    [InlineData("rim_lip", MaterialRole.RimLip)]
    [InlineData("lug_nut_a", MaterialRole.RimLip)]
    [InlineData("wheel_bolt", MaterialRole.RimLip)]
    [InlineData("rim_barrel", MaterialRole.RimInner)]
    [InlineData("wheel_inner", MaterialRole.RimInner)]
    [InlineData("brake_rotor_front", MaterialRole.BrakeRotor)]
    [InlineData("brake_caliper_rf", MaterialRole.BrakeCaliper)]
    [InlineData("wheel_spoke_a", MaterialRole.Rim)]
    public void ClassifiesWheelAndBrakeMaterialRolesAccurately(string materialName, MaterialRole expected)
    {
        Assert.Equal(expected, ModelBinParser.ClassifyMaterial(materialName));
    }

    [Fact]
    public void ExportGlbWritesExactMaterialRoleExtrasForWheelAndBrakeRoles()
    {
        var roles = new[]
        {
            MaterialRole.Rim,
            MaterialRole.RimLip,
            MaterialRole.RimInner,
            MaterialRole.BrakeRotor,
            MaterialRole.BrakeCaliper,
        };

        var subMeshes = roles.Select((role, idx) => new ParsedSubMesh
        {
            Name = $"mesh_{role}",
            MaterialId = idx,
            MaterialName = role.ToString(),
            MaterialRole = role,
            LodStart = 0,
            LodEnd = 0,
            UvChannelCount = 1,
            Vertices =
            [
                new DecodedVertex(new Vector3(0, 0, 0), Vector3.UnitX, [Vector2.Zero]),
                new DecodedVertex(new Vector3(0, 1, 0), Vector3.UnitX, [Vector2.UnitY]),
                new DecodedVertex(new Vector3(0, 0, 1), Vector3.UnitX, [Vector2.UnitX]),
            ],
            Indices = [0, 1, 2],
        }).ToList();

        var scene = new CarSceneModel
        {
            Slug = "role_test",
            ZipPath = "role_test.zip",
            Masks = null,
            LoadElapsedMs = 0,
            Parts =
            [
                new ParsedModelBin
                {
                    SourceName = "wheel_brake_test",
                    GrubVersion = "1.1",
                    ChunkVersions = new Dictionary<string, string>(),
                    Materials = [],
                    SubMeshes = subMeshes,
                },
            ],
        };

        var tmpGlb = Path.Combine(Path.GetTempPath(), $"fh6_roles_{Guid.NewGuid():N}.glb");
        try
        {
            MeshExporters.ExportGlb(scene, tmpGlb);
            var bytes = File.ReadAllBytes(tmpGlb);
            // GLB header (12B) + JSON chunk length (4B) + JSON chunk type (4B)
            var jsonLen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4));
            var json = System.Text.Encoding.UTF8.GetString(bytes, 20, jsonLen);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var exportedRoles = doc.RootElement.GetProperty("materials")
                .EnumerateArray()
                .Select(m => m.GetProperty("extras").GetProperty("role").GetString())
                .ToHashSet(StringComparer.Ordinal);

            foreach (var role in roles)
                Assert.Contains(role.ToString(), exportedRoles);
        }
        finally
        {
            try { if (File.Exists(tmpGlb)) File.Delete(tmpGlb); } catch { }
        }
    }

    [Fact]
    public void ExportGlbMergesMeshesByMaterialAndOmitsTexcoord1()
    {
        ParsedSubMesh MakeTri(string name, MaterialRole role, string matName, float xOffset) => new()
        {
            Name = name,
            MaterialId = 0,
            MaterialName = matName,
            MaterialRole = role,
            LodStart = 0,
            LodEnd = 0,
            UvChannelCount = 1,
            Vertices =
            [
                new DecodedVertex(new Vector3(xOffset, 0, 0), Vector3.UnitX, [Vector2.Zero]),
                new DecodedVertex(new Vector3(xOffset, 1, 0), Vector3.UnitX, [Vector2.UnitY]),
                new DecodedVertex(new Vector3(xOffset, 0, 1), Vector3.UnitX, [Vector2.UnitX]),
            ],
            Indices = [0, 1, 2],
        };

        // 3 个同材质 Rim 子网格 + 1 个 Tire 子网格 => 合并后应为 2 个 mesh / 2 个 node，且不含 TEXCOORD_1
        var scene = new CarSceneModel
        {
            Slug = "merge_test",
            ZipPath = "merge_test.zip",
            Masks = null,
            LoadElapsedMs = 0,
            Parts =
            [
                new ParsedModelBin
                {
                    SourceName = "p1",
                    GrubVersion = "1.1",
                    ChunkVersions = new Dictionary<string, string>(),
                    Materials = [],
                    SubMeshes =
                    [
                        MakeTri("rim_1", MaterialRole.Rim, "alloy", 0f),
                        MakeTri("rim_2", MaterialRole.Rim, "alloy", 1f),
                        MakeTri("rim_3", MaterialRole.Rim, "alloy", 2f),
                        MakeTri("tire_1", MaterialRole.Tire, "rubber", 0f),
                    ],
                },
            ],
        };

        var tmpGlb = Path.Combine(Path.GetTempPath(), $"fh6_merge_{Guid.NewGuid():N}.glb");
        try
        {
            MeshExporters.ExportGlb(scene, tmpGlb);
            var bytes = File.ReadAllBytes(tmpGlb);
            var jsonLen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12, 4));
            var json = System.Text.Encoding.UTF8.GetString(bytes, 20, jsonLen);
            using var doc = System.Text.Json.JsonDocument.Parse(json);

            Assert.Equal(2, doc.RootElement.GetProperty("nodes").GetArrayLength());
            Assert.Equal(2, doc.RootElement.GetProperty("meshes").GetArrayLength());

            foreach (var mesh in doc.RootElement.GetProperty("meshes").EnumerateArray())
            {
                var attrs = mesh.GetProperty("primitives")[0].GetProperty("attributes");
                Assert.True(attrs.TryGetProperty("POSITION", out _));
                Assert.True(attrs.TryGetProperty("NORMAL", out _));
                Assert.True(attrs.TryGetProperty("TEXCOORD_0", out _));
                Assert.False(attrs.TryGetProperty("TEXCOORD_1", out _));
            }
        }
        finally
        {
            try { if (File.Exists(tmpGlb)) File.Delete(tmpGlb); } catch { }
        }
    }
}
