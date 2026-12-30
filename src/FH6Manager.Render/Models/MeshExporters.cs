using System.Globalization;
using System.Numerics;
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

            materials.Add(new
            {
                name = $"{role}_{name}",
                pbrMetallicRoughness = new
                {
                    baseColorFactor = DefaultColorForRole(role),
                    metallicFactor = role is MaterialRole.Chrome or MaterialRole.Rim ? 0.9 : (role is MaterialRole.BodyPaint or MaterialRole.BodyLivery ? 0.45 : 0.1),
                    roughnessFactor = role is MaterialRole.Chrome ? 0.1 : (role is MaterialRole.Glass ? 0.08 : (role is MaterialRole.Tire ? 0.85 : (role is MaterialRole.Interior ? 0.78 : 0.35))),
                },
                extras = new { role = role.ToString() },
            });
            return idx;
        }

        int AddAccessorFloatVec(float[] data, int componentCount, string type, float[]? min = null, float[]? max = null, int target = 34962)
        {
            Align4(bin);
            var offset = (int)bin.Position;
            var bytes = new byte[data.Length * 4];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            bin.Write(bytes);

            var bvIdx = bufferViews.Count;
            bufferViews.Add(new { buffer = 0, byteOffset = offset, byteLength = bytes.Length, target });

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
            var bytes = new byte[indices.Length * 4];
            Buffer.BlockCopy(indices, 0, bytes, 0, bytes.Length);
            bin.Write(bytes);

            var bvIdx = bufferViews.Count;
            bufferViews.Add(new { buffer = 0, byteOffset = offset, byteLength = bytes.Length, target = 34963 });

            var accIdx = accessors.Count;
            accessors.Add(new { bufferView = bvIdx, componentType = 5125, count = indices.Length, type = "SCALAR" });
            return accIdx;
        }

        foreach (var part in scene.Parts)
        {
            foreach (var mesh in part.SubMeshes)
            {
                if (mesh.Vertices.Length == 0 || mesh.Indices.Length < 3) continue;

                var vCount = mesh.Vertices.Length;
                var positions = new float[vCount * 3];
                var normals = new float[vCount * 3];
                var uv0 = new float[vCount * 2];
                var uv1 = new float[vCount * 2];

                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;

                for (var i = 0; i < vCount; i++)
                {
                    var p = EnsureFinite(mesh.Vertices[i].Position, Vector3.Zero);
                    var n = EnsureFinite(mesh.Vertices[i].Normal, Vector3.UnitY);

                    // ForzaTech 为 DirectX 左手系 (-X 左)，glTF 2.0 / Three.js 为右手系 (+X 左)
                    var px = -p.X;
                    positions[i * 3 + 0] = px;
                    positions[i * 3 + 1] = p.Y;
                    positions[i * 3 + 2] = p.Z;
                    if (px < minX) minX = px; if (px > maxX) maxX = px;
                    if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
                    if (p.Z < minZ) minZ = p.Z; if (p.Z > maxZ) maxZ = p.Z;

                    normals[i * 3 + 0] = -n.X;
                    normals[i * 3 + 1] = n.Y;
                    normals[i * 3 + 2] = n.Z;

                    var uFallback = primaryUvChannel < mesh.Vertices[i].Uvs.Length ? mesh.Vertices[i].Uvs[primaryUvChannel] : Vector2.Zero;
                    var uSelected = mesh.MaterialRole == MaterialRole.Badge
                        ? uFallback
                        : (liveryUvChannel < mesh.Vertices[i].Uvs.Length ? mesh.Vertices[i].Uvs[liveryUvChannel] : uFallback);
                    var ux = float.IsFinite(uSelected.X) ? uSelected.X : 0f;
                    var uy = float.IsFinite(uSelected.Y) ? uSelected.Y : 0f;

                    // 品牌徽标使用 UV0，其余外观使用涂装 UV（UDIM 1001 车身 / 1002 车窗），双通道同步写入避免回退错误
                    uv0[i * 2 + 0] = ux;
                    uv0[i * 2 + 1] = uy;
                    uv1[i * 2 + 0] = ux;
                    uv1[i * 2 + 1] = uy;
                }

                // X 取反后翻转三角形绕序，保持正面朝外
                var flippedIndices = new uint[mesh.Indices.Length];
                Array.Copy(mesh.Indices, flippedIndices, mesh.Indices.Length);
                for (var i = 0; i + 2 < flippedIndices.Length; i += 3)
                    (flippedIndices[i + 1], flippedIndices[i + 2]) = (flippedIndices[i + 2], flippedIndices[i + 1]);

                var posAcc = AddAccessorFloatVec(positions, 3, "VEC3", [minX, minY, minZ], [maxX, maxY, maxZ]);
                var nrmAcc = AddAccessorFloatVec(normals, 3, "VEC3");
                var uv0Acc = AddAccessorFloatVec(uv0, 2, "VEC2");
                var uv1Acc = AddAccessorFloatVec(uv1, 2, "VEC2");
                var idxAcc = AddAccessorIndices(flippedIndices);
                var matIdx = EnsureMaterial(
                    mesh.MaterialRole,
                    mesh.MaterialName,
                    ModelBinParser.BuildBadgeTextureKey(mesh.BadgeTextureName, mesh.BadgeAlphaTextureName));

                var meshIdx = meshes.Count;
                meshes.Add(new
                {
                    name = mesh.Name,
                    primitives = new[]
                    {
                        new
                        {
                            attributes = new
                            {
                                POSITION = posAcc,
                                NORMAL = nrmAcc,
                                TEXCOORD_0 = uv0Acc,
                                TEXCOORD_1 = uv1Acc,
                            },
                            indices = idxAcc,
                            material = matIdx,
                        }
                    },
                });
                nodes.Add(new { name = mesh.Name, mesh = meshIdx });
            }
        }

        Align4(bin);
        var binBytes = bin.ToArray();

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
            ["buffers"] = new[] { new { byteLength = binBytes.Length } },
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
        var totalLen = 12 + 8 + jsonChunkLen + 8 + binBytes.Length;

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
        bw.Write((uint)binBytes.Length);
        bw.Write(0x004E4942u); // "BIN\0"
        bw.Write(binBytes);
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
        MaterialRole.Tire => [0.09, 0.09, 0.09, 1.0],
        MaterialRole.Rim => [0.65, 0.67, 0.7, 1.0],
        MaterialRole.Trim => [0.15, 0.15, 0.16, 1.0],
        MaterialRole.Interior => [0.11, 0.12, 0.15, 1.0],
        MaterialRole.Badge => [0.85, 0.87, 0.9, 1.0],
        _ => [0.55, 0.57, 0.6, 1.0],
    };

    private static Vector3 EnsureFinite(Vector3 v, Vector3 fallback) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) ? v : fallback;

    private static string SanitizeObjName(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray();
        return new string(chars);
    }
}
