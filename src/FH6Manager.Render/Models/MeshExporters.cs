using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace FH6Manager.Render.Models;

/// <summary>
/// 零依赖标准 3D 格式导出器：支持 Wavefront .obj 与二进制 glTF 2.0 (.glb)。
/// </summary>
public static class MeshExporters
{
    public static void ExportObj(CarSceneModel scene, string outputPath, int uvChannel = 0)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var inv = CultureInfo.InvariantCulture;
        using var writer = new StreamWriter(outputPath, append: false, new UTF8Encoding(false));
        writer.WriteLine($"# FH6 Toolkit Phase 0 export: {scene.Slug}");
        writer.WriteLine($"# Parts: {scene.Parts.Count}, SubMeshes: {scene.SubMeshCount}, Verts: {scene.TotalVertices}, Tris: {scene.TotalTriangles}");

        var vBase = 1;
        foreach (var part in scene.Parts)
        {
            foreach (var mesh in part.SubMeshes)
            {
                if (mesh.Vertices.Length == 0 || mesh.Indices.Length < 3) continue;

                var safeName = SanitizeObjName($"{Path.GetFileNameWithoutExtension(part.SourceName)}_{mesh.Name}");
                writer.WriteLine($"o {safeName}");
                writer.WriteLine($"usemtl {mesh.MaterialRole}_{SanitizeObjName(mesh.MaterialName)}");

                foreach (var v in mesh.Vertices)
                {
                    var p = EnsureFinite(v.Position, Vector3.Zero);
                    // ForzaTech 为 DirectX 左手系 (-X 左)，导出为右手系 (+X 左)
                    writer.WriteLine(string.Create(inv, $"v {-p.X:F6} {p.Y:F6} {p.Z:F6}"));
                }

                foreach (var v in mesh.Vertices)
                {
                    var n = EnsureFinite(v.Normal, Vector3.UnitY);
                    writer.WriteLine(string.Create(inv, $"vn {-n.X:F6} {n.Y:F6} {n.Z:F6}"));
                }

                foreach (var v in mesh.Vertices)
                {
                    var uv = uvChannel >= 0 && uvChannel < v.Uvs.Length ? v.Uvs[uvChannel] : Vector2.Zero;
                    if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) uv = Vector2.Zero;
                    writer.WriteLine(string.Create(inv, $"vt {uv.X:F6} {1f - uv.Y:F6}"));
                }

                for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
                {
                    var a = vBase + (int)mesh.Indices[i];
                    var b = vBase + (int)mesh.Indices[i + 1];
                    var c = vBase + (int)mesh.Indices[i + 2];
                    // X 取反后翻转三角形绕序，保持正面朝外
                    writer.WriteLine($"f {a}/{a}/{a} {c}/{c}/{c} {b}/{b}/{b}");
                }

                vBase += mesh.Vertices.Length;
            }
        }
    }

    public static void ExportGlb(CarSceneModel scene, string outputPath, int primaryUvChannel = 0, int liveryUvChannel = 3)
    {
        if (primaryUvChannel < 0)
            throw new ArgumentOutOfRangeException(nameof(primaryUvChannel), "UV 通道索引不能为负数。");
        if (liveryUvChannel < 0)
            throw new ArgumentOutOfRangeException(nameof(liveryUvChannel), "涂装 UV 通道索引不能为负数。");

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var bin = new MemoryStream();
        var bufferViews = new List<object>();
        var accessors = new List<object>();
        var materials = new List<object>();
        var matIndexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var images = new List<object>();
        var textures = new List<object>();
        var texIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var meshes = new List<object>();
        var nodes = new List<object>();

        int? EnsureEmbeddedTexture(string? texName)
        {
            if (string.IsNullOrWhiteSpace(texName)) return null;
            if (!scene.EmbeddedTextures.TryGetValue(texName, out var pngBytes) || pngBytes.Length == 0)
                return null;
            if (texIndexByName.TryGetValue(texName, out var existing))
                return existing;

            Align4(bin);
            var offset = (int)bin.Position;
            bin.Write(pngBytes);

            var bvIdx = bufferViews.Count;
            // glTF 2.0 规范：图像 bufferView 不应设置 target
            bufferViews.Add(new { buffer = 0, byteOffset = offset, byteLength = pngBytes.Length });

            var imgIdx = images.Count;
            images.Add(new
            {
                bufferView = bvIdx,
                mimeType = "image/png",
                name = Path.GetFileNameWithoutExtension(texName),
            });

            var texIdx = textures.Count;
            textures.Add(new { sampler = 0, source = imgIdx });
            texIndexByName[texName] = texIdx;
            return texIdx;
        }

        int EnsureMaterial(MaterialRole role, string name, string? badgeTextureName)
        {
            var key = $"{role}:{name}:{badgeTextureName}";
            if (matIndexByKey.TryGetValue(key, out var existing)) return existing;
            var idx = materials.Count;
            matIndexByKey[key] = idx;

            if (role == MaterialRole.Badge && EnsureEmbeddedTexture(badgeTextureName) is { } texIdx)
            {
                materials.Add(new
                {
                    name = $"{role}_{name}",
                    pbrMetallicRoughness = new
                    {
                        baseColorFactor = new[] { 1.0, 1.0, 1.0, 1.0 },
                        baseColorTexture = new { index = texIdx },
                        metallicFactor = 0.28,
                        roughnessFactor = 0.22,
                    },
                    alphaMode = "BLEND",
                    doubleSided = true,
                    extras = new { role = "Badge", hasTexture = true },
                });
                return idx;
            }

            if (role == MaterialRole.Glass)
            {
                materials.Add(new
                {
                    name = $"{role}_{name}",
                    pbrMetallicRoughness = new
                    {
                        baseColorFactor = DefaultColorForRole(role),
                        metallicFactor = DefaultMetallicForRole(role),
                        roughnessFactor = DefaultRoughnessForRole(role),
                    },
                    alphaMode = "BLEND",
                    extras = new { role = role.ToString() },
                });
                return idx;
            }

            materials.Add(new
            {
                name = $"{role}_{name}",
                pbrMetallicRoughness = new
                {
                    baseColorFactor = DefaultColorForRole(role),
                    metallicFactor = DefaultMetallicForRole(role),
                    roughnessFactor = DefaultRoughnessForRole(role),
                },
                extras = new { role = role.ToString() },
            });
            return idx;
        }

        int AddAccessorFloatVec(float[] data, int componentCount, string type, float[]? min = null, float[]? max = null, int target = 34962)
        {
            Align4(bin);
            var offset = (int)bin.Position;
            var rawBytes = MemoryMarshal.AsBytes(data.AsSpan());
            bin.Write(rawBytes);

            var bvIdx = bufferViews.Count;
            bufferViews.Add(new { buffer = 0, byteOffset = offset, byteLength = rawBytes.Length, target });

            var accIdx = accessors.Count;
            var count = data.Length / componentCount;
            if (min is not null && max is not null)
                accessors.Add(new { bufferView = bvIdx, componentType = 5126, count, type, min, max });
            else
                accessors.Add(new { bufferView = bvIdx, componentType = 5126, count, type });

            return accIdx;
        }

        int AddAccessorIndices(uint[] indices)
        {
            Align4(bin);
            var offset = (int)bin.Position;
            var rawBytes = MemoryMarshal.AsBytes(indices.AsSpan());
            bin.Write(rawBytes);

            var bvIdx = bufferViews.Count;
            bufferViews.Add(new { buffer = 0, byteOffset = offset, byteLength = rawBytes.Length, target = 34963 });

            var accIdx = accessors.Count;
            accessors.Add(new { bufferView = bvIdx, componentType = 5125, count = indices.Length, type = "SCALAR" });
            return accIdx;
        }

        // 按最终材质 matIdx 分组合并静态子网格，将 WebGL Draw Call 从 200-400 降至 ~10-15，并移除冗余 TEXCOORD_1。
        var groupsByMat = new Dictionary<int, (string GroupName, List<ParsedSubMesh> Meshes)>();
        var matOrder = new List<int>();

        foreach (var part in scene.Parts)
        {
            foreach (var mesh in part.SubMeshes)
            {
                if (mesh.Vertices.Length == 0 || mesh.Indices.Length < 3) continue;

                var matIdx = EnsureMaterial(
                    mesh.MaterialRole,
                    mesh.MaterialName,
                    ModelBinParser.BuildBadgeTextureKey(mesh));

                if (!groupsByMat.TryGetValue(matIdx, out var group))
                {
                    group = ($"{mesh.MaterialRole}_{matIdx}", new List<ParsedSubMesh>());
                    groupsByMat[matIdx] = group;
                    matOrder.Add(matIdx);
                }

                group.Meshes.Add(mesh);
            }
        }

        foreach (var matIdx in matOrder)
        {
            var (groupName, groupMeshes) = groupsByMat[matIdx];
            var totalVerts = 0;
            var totalIndices = 0;
            foreach (var mesh in groupMeshes)
            {
                totalVerts += mesh.Vertices.Length;
                totalIndices += mesh.Indices.Length - (mesh.Indices.Length % 3);
            }
            if (totalVerts == 0 || totalIndices < 3) continue;

            var positions = new float[totalVerts * 3];
            var normals = new float[totalVerts * 3];
            var uv0 = new float[totalVerts * 2];
            var indices = new uint[totalIndices];

            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

            var vOffset = 0;
            var iOffset = 0;

            foreach (var mesh in groupMeshes)
            {
                var vCount = mesh.Vertices.Length;
                var badgeUvChannel = mesh.MaterialRole == MaterialRole.Badge
                    ? SelectBadgeUvChannel(mesh.Vertices, mesh.UvChannelCount, primaryUvChannel)
                    : primaryUvChannel;

                for (var i = 0; i < vCount; i++)
                {
                    var dstV = vOffset + i;
                    var p = EnsureFinite(mesh.Vertices[i].Position, Vector3.Zero);
                    var n = EnsureFinite(mesh.Vertices[i].Normal, Vector3.UnitY);

                    // ForzaTech 为 DirectX 左手系 (-X 左)，glTF 2.0 / Three.js 为右手系 (+X 左)
                    var px = -p.X;
                    positions[dstV * 3 + 0] = px;
                    positions[dstV * 3 + 1] = p.Y;
                    positions[dstV * 3 + 2] = p.Z;
                    if (px < minX) minX = px; if (px > maxX) maxX = px;
                    if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
                    if (p.Z < minZ) minZ = p.Z; if (p.Z > maxZ) maxZ = p.Z;

                    normals[dstV * 3 + 0] = -n.X;
                    normals[dstV * 3 + 1] = n.Y;
                    normals[dstV * 3 + 2] = n.Z;

                    var uFallback = badgeUvChannel < mesh.Vertices[i].Uvs.Length ? mesh.Vertices[i].Uvs[badgeUvChannel] : Vector2.Zero;
                    var uSelected = mesh.MaterialRole == MaterialRole.Badge
                        ? uFallback
                        : (liveryUvChannel < mesh.Vertices[i].Uvs.Length ? mesh.Vertices[i].Uvs[liveryUvChannel] : uFallback);
                    uv0[dstV * 2 + 0] = float.IsFinite(uSelected.X) ? uSelected.X : 0f;
                    uv0[dstV * 2 + 1] = float.IsFinite(uSelected.Y) ? uSelected.Y : 0f;
                }

                // X 取反后翻转三角形绕序，保持正面朝外，并叠加当前组的顶点偏移
                var baseVertex = (uint)vOffset;
                var validIdxCount = mesh.Indices.Length - (mesh.Indices.Length % 3);
                for (var i = 0; i < validIdxCount; i += 3)
                {
                    indices[iOffset + i + 0] = baseVertex + mesh.Indices[i + 0];
                    indices[iOffset + i + 1] = baseVertex + mesh.Indices[i + 2];
                    indices[iOffset + i + 2] = baseVertex + mesh.Indices[i + 1];
                }

                vOffset += vCount;
                iOffset += validIdxCount;
            }

            var posAcc = AddAccessorFloatVec(positions, 3, "VEC3", [minX, minY, minZ], [maxX, maxY, maxZ]);
            var nrmAcc = AddAccessorFloatVec(normals, 3, "VEC3");
            var uv0Acc = AddAccessorFloatVec(uv0, 2, "VEC2");
            var idxAcc = AddAccessorIndices(indices);

            var meshIdx = meshes.Count;
            meshes.Add(new
            {
                name = groupName,
                primitives = new[]
                {
                    new
                    {
                        attributes = new
                        {
                            POSITION = posAcc,
                            NORMAL = nrmAcc,
                            TEXCOORD_0 = uv0Acc,
                        },
                        indices = idxAcc,
                        material = matIdx,
                    }
                },
            });
            nodes.Add(new { name = groupName, mesh = meshIdx });
        }

        if (nodes.Count == 0)
            throw new InvalidOperationException("场景中没有可导出的有效子网格。");

        Align4(bin);
        var hasBuffer = bin.TryGetBuffer(out var binSeg);
        var binLen = hasBuffer ? binSeg.Count : (int)bin.Length;

        var gltf = new Dictionary<string, object>
        {
            ["asset"] = new { version = "2.0", generator = "FH6Manager.Render" },
            ["scene"] = 0,
            ["scenes"] = new[] { new { name = scene.Slug, nodes = Enumerable.Range(0, nodes.Count).ToArray() } },
            ["nodes"] = nodes,
            ["meshes"] = meshes,
            ["materials"] = materials,
            ["accessors"] = accessors,
            ["bufferViews"] = bufferViews,
            ["buffers"] = new[] { new { byteLength = binLen } },
        };
        if (images.Count > 0)
        {
            gltf["samplers"] = new[] { new { magFilter = 9729, minFilter = 9987, wrapS = 33071, wrapT = 33071 } };
            gltf["images"] = images;
            gltf["textures"] = textures;
        }

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(gltf);
        var jsonPad = (4 - (jsonBytes.Length % 4)) % 4;
        var jsonChunkLen = jsonBytes.Length + jsonPad;
        var totalLen = 12 + 8 + jsonChunkLen + 8 + binLen;

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);
        // GLB Header (12B)
        bw.Write(0x46546C67u); // "glTF"
        bw.Write(2u);          // version 2
        bw.Write((uint)totalLen);
        // JSON Chunk
        bw.Write((uint)jsonChunkLen);
        bw.Write(0x4E4F534Au); // "JSON"
        bw.Write(jsonBytes);
        for (var p = 0; p < jsonPad; p++) bw.Write((byte)0x20);
        // BIN Chunk
        bw.Write((uint)binLen);
        bw.Write(0x004E4942u); // "BIN\0"
        if (hasBuffer)
            bw.Write(binSeg.Array!, binSeg.Offset, binSeg.Count);
        else
            bw.Write(bin.ToArray());
    }

    private static void Align4(MemoryStream ms)
    {
        var pad = (4 - ((int)ms.Position % 4)) % 4;
        for (var i = 0; i < pad; i++) ms.WriteByte(0);
    }

    private static double[] DefaultColorForRole(MaterialRole role) => role switch
    {
        MaterialRole.BodyLivery => [0.95, 0.95, 0.95, 1.0],
        MaterialRole.BodyPaint => [0.78, 0.12, 0.12, 1.0],
        MaterialRole.Glass => [0.08, 0.1, 0.12, 0.55],
        MaterialRole.Chrome => [0.92, 0.92, 0.94, 1.0],
        MaterialRole.Tire => [0.11, 0.12, 0.14, 1.0],
        MaterialRole.Rim => [0.73, 0.76, 0.81, 1.0],
        MaterialRole.RimLip => [0.86, 0.89, 0.93, 1.0],
        MaterialRole.RimInner => [0.21, 0.24, 0.27, 1.0],
        MaterialRole.BrakeRotor => [0.60, 0.64, 0.67, 1.0],
        MaterialRole.BrakeCaliper => [0.23, 0.25, 0.30, 1.0],
        MaterialRole.Trim => [0.15, 0.15, 0.16, 1.0],
        MaterialRole.Interior => [0.11, 0.12, 0.15, 1.0],
        MaterialRole.Badge => [0.85, 0.87, 0.9, 1.0],
        _ => [0.55, 0.57, 0.6, 1.0],
    };

    private static double DefaultMetallicForRole(MaterialRole role) => role switch
    {
        MaterialRole.Chrome or MaterialRole.RimLip => 0.96,
        MaterialRole.Rim or MaterialRole.BrakeRotor => 0.90,
        MaterialRole.RimInner => 0.72,
        MaterialRole.BodyPaint or MaterialRole.BodyLivery or MaterialRole.BrakeCaliper => 0.45,
        _ => 0.10,
    };

    private static double DefaultRoughnessForRole(MaterialRole role) => role switch
    {
        MaterialRole.Glass => 0.08,
        MaterialRole.Chrome or MaterialRole.RimLip => 0.10,
        MaterialRole.Rim => 0.20,
        MaterialRole.BrakeCaliper => 0.28,
        MaterialRole.BrakeRotor => 0.36,
        MaterialRole.RimInner => 0.44,
        MaterialRole.Tire => 0.76,
        MaterialRole.Interior => 0.78,
        _ => 0.35,
    };

    private static int SelectBadgeUvChannel(DecodedVertex[] vertices, int uvChannelCount, int primaryUvChannel)
    {
        if (uvChannelCount <= 1 || !IsDegenerateUvChannel(vertices, primaryUvChannel))
            return primaryUvChannel;

        var firstValid = -1;
        for (var ch = 0; ch < uvChannelCount; ch++)
        {
            if (ch == primaryUvChannel) continue;
            if (IsDegenerateUvChannel(vertices, ch)) continue;

            if (firstValid < 0) firstValid = ch;

            var inUnit = 0;
            var total = 0;
            for (var i = 0; i < vertices.Length; i++)
            {
                if (ch >= vertices[i].Uvs.Length) continue;
                var uv = vertices[i].Uvs[ch];
                if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) continue;
                total++;
                if (uv.X >= -0.25f && uv.X <= 1.25f && uv.Y >= -0.25f && uv.Y <= 1.25f)
                    inUnit++;
            }

            if (total > 0 && inUnit * 2 >= total)
                return ch;
        }

        return firstValid >= 0 ? firstValid : primaryUvChannel;
    }

    private static bool IsDegenerateUvChannel(DecodedVertex[] vertices, int channel)
    {
        var minU = float.MaxValue;
        var maxU = float.MinValue;
        var minV = float.MaxValue;
        var maxV = float.MinValue;
        var validCount = 0;

        for (var i = 0; i < vertices.Length; i++)
        {
            if (channel >= vertices[i].Uvs.Length) continue;
            var uv = vertices[i].Uvs[channel];
            if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) continue;
            if (uv.X < minU) minU = uv.X;
            if (uv.X > maxU) maxU = uv.X;
            if (uv.Y < minV) minV = uv.Y;
            if (uv.Y > maxV) maxV = uv.Y;
            validCount++;
        }

        if (validCount == 0) return true;
        return (maxU - minU) < 1e-4f && (maxV - minV) < 1e-4f;
    }

    private static Vector3 EnsureFinite(Vector3 v, Vector3 fallback) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) ? v : fallback;

    private static string SanitizeObjName(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray();
        return new string(chars);
    }
}
