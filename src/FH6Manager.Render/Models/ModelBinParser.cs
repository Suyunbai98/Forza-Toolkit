using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using FH6Manager.Render.Containers;

namespace FH6Manager.Render.Models;

public enum MaterialRole
{
    Other,
    BodyLivery,
    BodyPaint,
    Glass,
    Chrome,
    Tire,
    Rim,
    RimLip,
    RimInner,
    BrakeRotor,
    BrakeCaliper,
    Light,
    Trim,
    Interior,
    Badge,
}

public sealed record ParsedMaterial(
    int Id,
    string Name,
    MaterialRole Role,
    string? BadgeTextureName = null,
    string? BadgeAlphaTextureName = null,
    string? BadgeTexturePath = null,
    string? BadgeAlphaTexturePath = null,
    string? BadgeRmaoTexturePath = null,
    string? BadgeNormalTexturePath = null,
    uint? BadgeTintRgb = null);

public sealed record DecodedVertex(
    Vector3 Position,
    Vector3 Normal,
    Vector2[] Uvs,
    byte ColorAlpha = 255);

public sealed class ParsedSubMesh
{
    public required string Name { get; init; }
    public required int MaterialId { get; init; }
    public required MaterialRole MaterialRole { get; init; }
    public required string MaterialName { get; init; }
    public string? BadgeTextureName { get; init; }
    public string? BadgeAlphaTextureName { get; init; }
    public string? BadgeTexturePath { get; init; }
    public string? BadgeAlphaTexturePath { get; init; }
    public string? BadgeRmaoTexturePath { get; init; }
    public string? BadgeNormalTexturePath { get; init; }
    public uint? BadgeTintRgb { get; init; }
    public required byte LodStart { get; init; }
    public required byte LodEnd { get; init; }
    public required int UvChannelCount { get; init; }
    public required DecodedVertex[] Vertices { get; init; }
    public required uint[] Indices { get; init; }

    public int TriangleCount => Indices.Length / 3;
}

public sealed class ParsedModelBin
{
    public required string SourceName { get; init; }
    public required string GrubVersion { get; init; }
    public required IReadOnlyDictionary<string, string> ChunkVersions { get; init; }
    public required IReadOnlyList<ParsedMaterial> Materials { get; init; }
    public required IReadOnlyList<ParsedSubMesh> SubMeshes { get; init; }
}

/// <summary>
/// Forza Horizon 6 .modelbin 干净室解析器（burG v1.1 / Modl 1.4 / Mesh 1.12 / VLay 1.1 / VerB 1.1 / IndB 1.0）。
/// 支持 3D 车模网格与 Vinyls.zip 内 2D 拉花图元三角网。
/// </summary>
public static class ModelBinParser
{
    private const int MeshTailTransformBytes = 112; // 5 * uvBounds(16B) + posScale(16B) + posTranslate(16B)
    private static readonly Regex SwatchbinPathRegex = new(
        @"([A-Za-z0-9_\-\\/\.]+\.swatchbin)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MaterialBinPathRegex = new(
        @"([A-Za-z0-9_\-\\/\.]+\.materialbin)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed record VLayoutElement(
        string Semantic,
        int SemanticIndex,
        int InputSlot,
        uint DxgiFormat,
        int OffsetInSlot);

    private sealed record VLayout(int Id, IReadOnlyList<VLayoutElement> Elements);

    private sealed record RawBuffer(int Id, uint Count, ushort Stride, uint DxgiFormat, byte[] Data);

    private readonly record struct VbBinding(uint VbId, uint Slot, uint Stride, uint ByteOffset);

    private sealed record SkelBone(string Name, short ParentIndex, Matrix4x4 LocalMatrix);

    public static ParsedModelBin Parse(byte[] bytes, string sourceName, bool lod0Only = true)
    {
        var grub = GrubContainer.Parse(bytes);
        var raw = grub.RawData;

        var chunkVersions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var b in grub.Blobs)
            chunkVersions.TryAdd(b.Tag, b.VersionText);

        var materials = ParseMaterials(grub, raw, sourceName);
        var matById = materials.ToDictionary(m => m.Id);

        var worldBones = ParseSkeletonWorldMatrices(grub, raw);
        var layouts = ParseVertexLayouts(grub, raw);
        var indexBuffers = ParseBuffers(grub, raw, "IndB");
        var vertexBuffers = ParseBuffers(grub, raw, "VerB");

        var subMeshes = new List<ParsedSubMesh>();
        var meshIndex = 0;

        foreach (var blob in grub.GetBlobs("Mesh"))
        {
            meshIndex++;
            var meshName = blob.TryGetName(raw) ?? $"{Path.GetFileNameWithoutExtension(sourceName)}_{meshIndex}";
            var data = blob.GetDataSpan(raw);
            if (data.Length < 62 + MeshTailTransformBytes) continue;

            var lodStart = data[0x0C];
            var lodEnd = data[0x0D];
            if (lod0Only && !IsLod0(lodStart, meshName))
                continue;

            var materialId = BinaryPrimitives.ReadInt16LittleEndian(data[0x02..]);
            if (materialId < 0 || meshName.Equals("Shadow", StringComparison.OrdinalIgnoreCase))
                continue;

            var boneIdx = BinaryPrimitives.ReadInt16LittleEndian(data[0x08..]);
            Matrix4x4? boneWorld = boneIdx >= 0 && boneIdx < worldBones.Length && !worldBones[boneIdx].IsIdentity
                ? worldBones[boneIdx]
                : null;

            var vlayId = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[0x1C..]);
            var startIndex = BinaryPrimitives.ReadUInt32LittleEndian(data[0x22..]);
            var baseVertex = BinaryPrimitives.ReadInt32LittleEndian(data[0x26..]);
            var indexCount = BinaryPrimitives.ReadUInt32LittleEndian(data[0x2A..]);
            var vertexCount = BinaryPrimitives.ReadUInt32LittleEndian(data[0x36..]);
            var morphIndexCount = BinaryPrimitives.ReadUInt32LittleEndian(data[0x3A..]);

            if (indexCount < 3 || vertexCount == 0 || indexCount > 10_000_000 || vertexCount > 2_000_000)
                continue;

            var bindPos = 0x3E + (long)morphIndexCount * 4;
            var tailStart = data.Length - MeshTailTransformBytes;
            if (bindPos + 8 > tailStart) continue;

            // 读取尾部 5×uvBounds + posScale + posTranslate
            var tail = data[tailStart..];
            var uvBounds = new Vector4[5];
            for (var u = 0; u < 5; u++)
            {
                var off = u * 16;
                uvBounds[u] = new Vector4(
                    BinaryPrimitives.ReadSingleLittleEndian(tail[off..]),
                    BinaryPrimitives.ReadSingleLittleEndian(tail[(off + 4)..]),
                    BinaryPrimitives.ReadSingleLittleEndian(tail[(off + 8)..]),
                    BinaryPrimitives.ReadSingleLittleEndian(tail[(off + 12)..]));
            }

            var posScale = ReadVec3(tail[80..]);
            var posTranslate = ReadVec3(tail[96..]);

            // 绑定表：u32 ibId + u32 vbBindCount + vbBindCount × 20B（或 16B 变体兼容）
            var ibId = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(int)bindPos..]);
            var vbCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[((int)bindPos + 4)..]);
            var bindings = new List<VbBinding>();

            if (vbCount is > 0 and <= 8)
            {
                var cursor = (int)bindPos + 8;
                var remaining = tailStart - cursor;
                var entrySize = remaining >= vbCount * 20 ? 20 : 16;
                for (var vi = 0; vi < vbCount && cursor + entrySize <= tailStart; vi++)
                {
                    var vbId = BinaryPrimitives.ReadUInt32LittleEndian(data[cursor..]);
                    var slot = BinaryPrimitives.ReadUInt32LittleEndian(data[(cursor + 4)..]);
                    var stride = BinaryPrimitives.ReadUInt32LittleEndian(data[(cursor + 8)..]);
                    var byteOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[(cursor + 12)..]);
                    bindings.Add(new VbBinding(vbId, slot, stride, byteOffset));
                    cursor += entrySize;
                }
            }

            if (bindings.Count == 0) continue;
            if (!layouts.TryGetValue(vlayId, out var layout))
                layout = layouts.Values.FirstOrDefault();
            if (layout is null) continue;

            if (!indexBuffers.TryGetValue(ibId, out var ib))
                ib = indexBuffers.Values.FirstOrDefault();
            if (ib is null) continue;

            var parsed = BuildSubMesh(
                meshName, materialId, matById, lodStart, lodEnd,
                layout, ib, vertexBuffers, bindings,
                startIndex, baseVertex, indexCount, vertexCount,
                uvBounds, posScale, posTranslate, boneWorld);

            if (parsed is not null)
                subMeshes.Add(parsed);
        }

        return new ParsedModelBin
        {
            SourceName = sourceName,
            GrubVersion = $"{grub.VersionMajor}.{grub.VersionMinor}",
            ChunkVersions = chunkVersions,
            Materials = materials,
            SubMeshes = subMeshes,
        };
    }

    private static ParsedSubMesh? BuildSubMesh(
        string name,
        int materialId,
        Dictionary<int, ParsedMaterial> matById,
        byte lodStart,
        byte lodEnd,
        VLayout layout,
        RawBuffer ib,
        Dictionary<int, RawBuffer> vertexBuffers,
        List<VbBinding> bindings,
        uint startIndex,
        int baseVertex,
        uint indexCount,
        uint vertexCount,
        Vector4[] uvBounds,
        Vector3 posScale,
        Vector3 posTranslate,
        Matrix4x4? boneWorld)
    {
        // 提取全局索引列表
        var rawIndices = new int[indexCount];
        var minIdx = int.MaxValue;
        var maxIdx = int.MinValue;
        var ibStride = ib.Stride > 0 ? ib.Stride : (ib.DxgiFormat == 42 ? 4 : 2);

        for (var i = 0; i < indexCount; i++)
        {
            var bytePos = ((long)startIndex + i) * ibStride;
            if (bytePos < 0 || bytePos + ibStride > ib.Data.Length) return null;

            var idx = ibStride == 4
                ? (int)BinaryPrimitives.ReadUInt32LittleEndian(ib.Data.AsSpan((int)bytePos, 4))
                : BinaryPrimitives.ReadUInt16LittleEndian(ib.Data.AsSpan((int)bytePos, 2));
            rawIndices[i] = idx;
            if (idx < minIdx) minIdx = idx;
            if (idx > maxIdx) maxIdx = idx;
        }

        var localCount = Math.Max((int)vertexCount, maxIdx - minIdx + 1);
        if (localCount <= 0 || localCount > 2_000_000) return null;

        // 建立 slot → 绑定流
        var bindingBySlot = new Dictionary<int, (VbBinding Binding, RawBuffer Buffer)>();
        foreach (var b in bindings)
        {
            if (vertexBuffers.TryGetValue((int)b.VbId, out var vb))
                bindingBySlot[(int)b.Slot] = (b, vb);
        }

        var posElem = layout.Elements.FirstOrDefault(e => e.Semantic == "POSITION");
        if (posElem is null || !bindingBySlot.TryGetValue(posElem.InputSlot, out var posStream))
            return null;

        var normElem = layout.Elements.FirstOrDefault(e => e.Semantic == "NORMAL");
        var colorElem = layout.Elements.FirstOrDefault(e => e.Semantic == "COLOR");
        var uvElems = layout.Elements
            .Where(e => e.Semantic == "TEXCOORD")
            .OrderBy(e => e.SemanticIndex)
            .ToList();

        var uvChannels = uvElems.Count > 0 ? Math.Min(5, uvElems.Max(e => e.SemanticIndex) + 1) : 0;

        // 为避免负 baseVertex 或稀疏索引，按出现过的 rawIndex 重新紧凑映射顶点
        var remap = new Dictionary<int, uint>(Math.Min(localCount, 65536));
        var vertices = new List<DecodedVertex>(Math.Min(localCount, 65536));
        var outIndices = new uint[indexCount];

        for (var i = 0; i < rawIndices.Length; i++)
        {
            var rIdx = rawIndices[i];
            if (!remap.TryGetValue(rIdx, out var outIdx))
            {
                var vIndex = rIdx + baseVertex;
                float? normalXFromPosW = null;
                if (!TryReadPositionAndNormalX(posStream.Buffer, posStream.Binding, posElem, vIndex, out var rawPos, out normalXFromPosW))
                    rawPos = Vector3.Zero;

                var pos = posElem.DxgiFormat == 13
                    ? rawPos * posScale + posTranslate
                    : rawPos;
                if (boneWorld is { } bw)
                    pos = Vector3.Transform(pos, bw);
                if (!IsFinite(pos)) pos = Vector3.Zero;

                var normal = Vector3.UnitY;
                if (normElem is not null && bindingBySlot.TryGetValue(normElem.InputSlot, out var normStream))
                {
                    if (TryReadNormal(normStream.Buffer, normStream.Binding, normElem, vIndex, normalXFromPosW, out var n) && IsFinite(n) && n.LengthSquared() > 1e-6f)
                        normal = Vector3.Normalize(n);
                }
                if (boneWorld is { } bwn)
                {
                    var tn = Vector3.TransformNormal(normal, bwn);
                    if (IsFinite(tn) && tn.LengthSquared() > 1e-8f)
                        normal = Vector3.Normalize(tn);
                }

                var uvs = new Vector2[uvChannels];
                foreach (var ue in uvElems)
                {
                    if (ue.SemanticIndex >= uvChannels) continue;
                    if (!bindingBySlot.TryGetValue(ue.InputSlot, out var uvStream)) continue;
                    if (!TryReadUv(uvStream.Buffer, uvStream.Binding, ue, vIndex, out var rawUv)) continue;

                    var decodedUv = ue.DxgiFormat == 35
                        ? UnpackUv(rawUv, uvBounds[ue.SemanticIndex])
                        : rawUv;
                    if (IsFinite(decodedUv))
                        uvs[ue.SemanticIndex] = decodedUv;
                }

                byte colorAlpha = 255;
                if (colorElem is not null && bindingBySlot.TryGetValue(colorElem.InputSlot, out var colorStream))
                    TryReadColorAlpha(colorStream.Buffer, colorStream.Binding, colorElem, vIndex, out colorAlpha);

                outIdx = (uint)vertices.Count;
                remap[rIdx] = outIdx;
                vertices.Add(new DecodedVertex(pos, normal, uvs, colorAlpha));
            }

            outIndices[i] = outIdx;
        }

        // 若缺少法线元素，自动计算平滑面法线兜底
        if (normElem is null)
            ComputeFaceNormals(vertices, outIndices);

        var mat = matById.TryGetValue(materialId, out var foundMat) ? foundMat : null;
        return new ParsedSubMesh
        {
            Name = name,
            MaterialId = materialId,
            MaterialName = mat?.Name ?? $"mat_{materialId}",
            MaterialRole = mat?.Role ?? MaterialRole.Other,
            BadgeTextureName = mat?.BadgeTextureName,
            BadgeAlphaTextureName = mat?.BadgeAlphaTextureName,
            BadgeTexturePath = mat?.BadgeTexturePath,
            BadgeAlphaTexturePath = mat?.BadgeAlphaTexturePath,
            BadgeRmaoTexturePath = mat?.BadgeRmaoTexturePath,
            BadgeNormalTexturePath = mat?.BadgeNormalTexturePath,
            BadgeTintRgb = mat?.BadgeTintRgb,
            LodStart = lodStart,
            LodEnd = lodEnd,
            UvChannelCount = uvChannels,
            Vertices = vertices.ToArray(),
            Indices = outIndices,
        };
    }

    private static bool TryReadPositionAndNormalX(
        RawBuffer vb,
        VbBinding binding,
        VLayoutElement elem,
        int vertexIndex,
        out Vector3 value,
        out float? normalX)
    {
        value = default;
        normalX = null;
        var stride = binding.Stride > 0 ? (int)binding.Stride : vb.Stride;
        var pos = (long)binding.ByteOffset + (long)vertexIndex * stride + elem.OffsetInSlot;
        if (stride <= 0 || pos < 0) return false;

        switch (elem.DxgiFormat)
        {
            case 13: // R16G16B16A16_SNORM（W 分量为 ForzaTech 拆分法线的 X 分量）
                if (pos + 6 > vb.Data.Length) return false;
                value = new Vector3(
                    ReadSnorm16(vb.Data.AsSpan((int)pos, 2)),
                    ReadSnorm16(vb.Data.AsSpan((int)pos + 2, 2)),
                    ReadSnorm16(vb.Data.AsSpan((int)pos + 4, 2)));
                if (pos + 8 <= vb.Data.Length)
                    normalX = ReadSnorm16(vb.Data.AsSpan((int)pos + 6, 2));
                return true;

            case 6: // R32G32B32_FLOAT
            case 2: // R32G32B32A32_FLOAT
                if (pos + 12 > vb.Data.Length) return false;
                value = ReadVec3(vb.Data.AsSpan((int)pos, 12));
                return true;

            case 10: // R16G16B16A16_FLOAT
                if (pos + 6 > vb.Data.Length) return false;
                value = new Vector3(
                    (float)BinaryPrimitives.ReadHalfLittleEndian(vb.Data.AsSpan((int)pos, 2)),
                    (float)BinaryPrimitives.ReadHalfLittleEndian(vb.Data.AsSpan((int)pos + 2, 2)),
                    (float)BinaryPrimitives.ReadHalfLittleEndian(vb.Data.AsSpan((int)pos + 4, 2)));
                return true;

            default:
                return false;
        }
    }

    private static bool TryReadNormal(
        RawBuffer vb,
        VbBinding binding,
        VLayoutElement elem,
        int vertexIndex,
        float? normalXFromPosW,
        out Vector3 normal)
    {
        normal = Vector3.UnitY;
        var stride = binding.Stride > 0 ? (int)binding.Stride : vb.Stride;
        var pos = (long)binding.ByteOffset + (long)vertexIndex * stride + elem.OffsetInSlot;
        if (stride <= 0 || pos < 0) return false;

        switch (elem.DxgiFormat)
        {
            case 37: // R16G16_SNORM：ForzaTech 拆分法线 (POSITION.W, NORMAL.X, NORMAL.Y)
                if (pos + 4 > vb.Data.Length) return false;
                var a = ReadSnorm16(vb.Data.AsSpan((int)pos, 2));
                var b = ReadSnorm16(vb.Data.AsSpan((int)pos + 2, 2));
                normal = normalXFromPosW.HasValue
                    ? new Vector3(normalXFromPosW.Value, a, b)
                    : DecodeOctahedralNormal(a, b);
                return true;

            case 24: // R10G10B10A2_UNORM
                if (pos + 4 > vb.Data.Length) return false;
                var packed = BinaryPrimitives.ReadUInt32LittleEndian(vb.Data.AsSpan((int)pos, 4));
                var nx = ((packed & 0x3FF) / 1023f) * 2f - 1f;
                var ny = (((packed >> 10) & 0x3FF) / 1023f) * 2f - 1f;
                var nz = (((packed >> 20) & 0x3FF) / 1023f) * 2f - 1f;
                normal = new Vector3(nx, ny, nz);
                return true;

            case 6: // R32G32B32_FLOAT
                if (pos + 12 > vb.Data.Length) return false;
                normal = ReadVec3(vb.Data.AsSpan((int)pos, 12));
                return true;

            case 13: // R16G16B16A16_SNORM
                if (pos + 6 > vb.Data.Length) return false;
                normal = new Vector3(
                    ReadSnorm16(vb.Data.AsSpan((int)pos, 2)),
                    ReadSnorm16(vb.Data.AsSpan((int)pos + 2, 2)),
                    ReadSnorm16(vb.Data.AsSpan((int)pos + 4, 2)));
                return true;

            default:
                return false;
        }
    }

    private static bool TryReadUv(RawBuffer vb, VbBinding binding, VLayoutElement elem, int vertexIndex, out Vector2 uv)
    {
        uv = Vector2.Zero;
        var stride = binding.Stride > 0 ? (int)binding.Stride : vb.Stride;
        var pos = (long)binding.ByteOffset + (long)vertexIndex * stride + elem.OffsetInSlot;
        if (stride <= 0 || pos < 0) return false;

        switch (elem.DxgiFormat)
        {
            case 35: // R16G16_UNORM
                if (pos + 4 > vb.Data.Length) return false;
                uv = new Vector2(
                    BinaryPrimitives.ReadUInt16LittleEndian(vb.Data.AsSpan((int)pos, 2)) / 65535f,
                    BinaryPrimitives.ReadUInt16LittleEndian(vb.Data.AsSpan((int)pos + 2, 2)) / 65535f);
                return true;

            case 34: // R16G16_FLOAT
                if (pos + 4 > vb.Data.Length) return false;
                uv = new Vector2(
                    (float)BinaryPrimitives.ReadHalfLittleEndian(vb.Data.AsSpan((int)pos, 2)),
                    (float)BinaryPrimitives.ReadHalfLittleEndian(vb.Data.AsSpan((int)pos + 2, 2)));
                return true;

            case 16: // R32G32_FLOAT
                if (pos + 8 > vb.Data.Length) return false;
                uv = new Vector2(
                    BinaryPrimitives.ReadSingleLittleEndian(vb.Data.AsSpan((int)pos, 4)),
                    BinaryPrimitives.ReadSingleLittleEndian(vb.Data.AsSpan((int)pos + 4, 4)));
                return true;

            default:
                return false;
        }
    }

    private static bool TryReadColorAlpha(RawBuffer vb, VbBinding binding, VLayoutElement elem, int vertexIndex, out byte alpha)
    {
        alpha = 255;
        var stride = binding.Stride > 0 ? (int)binding.Stride : vb.Stride;
        var pos = (long)binding.ByteOffset + (long)vertexIndex * stride + elem.OffsetInSlot;
        if (stride <= 0 || pos < 0) return false;

        switch (elem.DxgiFormat)
        {
            case 28: // DXGI_FORMAT_R8G8B8A8_UNORM
            case 87: // DXGI_FORMAT_B8G8R8A8_UNORM
                if (pos + 4 > vb.Data.Length) return false;
                alpha = vb.Data[(int)pos + 3];
                return true;

            case 2: // DXGI_FORMAT_R32G32B32A32_FLOAT
                if (pos + 16 > vb.Data.Length) return false;
                var a = BinaryPrimitives.ReadSingleLittleEndian(vb.Data.AsSpan((int)pos + 12, 4));
                if (!float.IsFinite(a)) return false;
                alpha = (byte)MathF.Round(Math.Clamp(a, 0f, 1f) * 255f);
                return true;

            default:
                return false;
        }
    }

    private static Vector2 UnpackUv(Vector2 unorm, Vector4 bounds)
    {
        var u = bounds.X + unorm.X * bounds.Y;
        var v = bounds.Z + unorm.Y * bounds.W;
        return new Vector2(u, v);
    }

    private static Vector3 DecodeOctahedralNormal(float ox, float oy)
    {
        var z = 1f - MathF.Abs(ox) - MathF.Abs(oy);
        var x = ox;
        var y = oy;
        if (z < 0f)
        {
            var oldX = x;
            x = (1f - MathF.Abs(y)) * (oldX >= 0f ? 1f : -1f);
            y = (1f - MathF.Abs(oldX)) * (y >= 0f ? 1f : -1f);
        }

        var v = new Vector3(x, y, z);
        var lenSq = v.LengthSquared();
        return lenSq > 1e-8f ? v / MathF.Sqrt(lenSq) : Vector3.UnitY;
    }

    private static void ComputeFaceNormals(List<DecodedVertex> vertices, uint[] indices)
    {
        var accum = new Vector3[vertices.Count];
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            var a = (int)indices[i];
            var b = (int)indices[i + 1];
            var c = (int)indices[i + 2];
            var e1 = vertices[b].Position - vertices[a].Position;
            var e2 = vertices[c].Position - vertices[a].Position;
            var n = Vector3.Cross(e1, e2);
            if (!IsFinite(n)) continue;
            accum[a] += n;
            accum[b] += n;
            accum[c] += n;
        }

        for (var i = 0; i < vertices.Count; i++)
        {
            var lenSq = accum[i].LengthSquared();
            var n = lenSq > 1e-10f ? accum[i] / MathF.Sqrt(lenSq) : Vector3.UnitY;
            vertices[i] = vertices[i] with { Normal = n };
        }
    }

    public static ParsedModelBin ParseLowestLod(byte[] bytes, string sourceName)
    {
        var all = Parse(bytes, sourceName, lod0Only: false);
        if (all.SubMeshes.Count == 0)
            return all;

        var minLod = all.SubMeshes.Min(m => m.LodStart);
        var filtered = all.SubMeshes.Where(m => m.LodStart == minLod).ToList();
        return new ParsedModelBin
        {
            SourceName = all.SourceName,
            GrubVersion = all.GrubVersion,
            ChunkVersions = all.ChunkVersions,
            Materials = all.Materials,
            SubMeshes = filtered,
        };
    }

    public static IReadOnlyDictionary<string, Matrix4x4> ParseSkeletonBoneMap(byte[] bytes)
    {
        var grub = GrubContainer.Parse(bytes);
        var raw = grub.RawData;
        var (names, world) = ParseSkeletonBones(grub, raw);
        var map = new Dictionary<string, Matrix4x4>(names.Length, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Length; i++)
        {
            if (!string.IsNullOrEmpty(names[i]))
                map[names[i]] = world[i];
        }

        return map;
    }

    private static Matrix4x4[] ParseSkeletonWorldMatrices(GrubContainer grub, ReadOnlySpan<byte> raw) =>
        ParseSkeletonBones(grub, raw).World;

    private static (string[] Names, Matrix4x4[] World) ParseSkeletonBones(GrubContainer grub, ReadOnlySpan<byte> raw)
    {
        var skelBlob = grub.GetBlobs("Skel").FirstOrDefault();
        if (skelBlob is null) return ([], []);

        var data = skelBlob.GetDataSpan(raw);
        if (data.Length < 2) return ([], []);

        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[0..]);
        if (count == 0 || count > 2048) return ([], []);

        var bones = new SkelBone[count];
        var names = new string[count];
        var pos = 2;
        for (var i = 0; i < count; i++)
        {
            if (pos + 4 > data.Length) return ([], []);
            var nameLen = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            if (nameLen > 1024 || pos + nameLen + 6 + 64 > data.Length) return ([], []);

            var name = Encoding.ASCII.GetString(data.Slice(pos, (int)nameLen)).TrimEnd('\0');
            pos += (int)nameLen;

            var parentIdx = BinaryPrimitives.ReadInt16LittleEndian(data[pos..]);
            // data[pos + 2..4] firstChildIdx, data[pos + 4..6] nextSiblingIdx
            pos += 6;

            var m = new Matrix4x4(
                BinaryPrimitives.ReadSingleLittleEndian(data[pos..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 4)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 8)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 12)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 16)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 20)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 24)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 28)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 32)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 36)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 40)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 44)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 48)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 52)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 56)..]),
                BinaryPrimitives.ReadSingleLittleEndian(data[(pos + 60)..]));
            pos += 64;

            bones[i] = new SkelBone(name, parentIdx, m);
            names[i] = name;
        }

        var world = new Matrix4x4[count];
        var computed = new bool[count];
        var visiting = new bool[count];

        Matrix4x4 GetWorld(int idx)
        {
            if (computed[idx]) return world[idx];
            if (visiting[idx]) return bones[idx].LocalMatrix;
            visiting[idx] = true;

            var b = bones[idx];
            var w = b.ParentIndex >= 0 && b.ParentIndex < count
                ? b.LocalMatrix * GetWorld(b.ParentIndex)
                : b.LocalMatrix;

            world[idx] = w;
            computed[idx] = true;
            visiting[idx] = false;
            return w;
        }

        for (var i = 0; i < count; i++)
            GetWorld(i);

        return (names, world);
    }

    public static string? BuildBadgeTextureKey(string? baseTex, string? alphaTex)
    {
        var hasBase = !string.IsNullOrWhiteSpace(baseTex);
        var hasAlpha = !string.IsNullOrWhiteSpace(alphaTex);
        if (!hasBase && !hasAlpha) return null;
        if (!hasAlpha) return baseTex;
        return $"{(hasBase ? baseTex : "chrome")}|{alphaTex}";
    }

    public static string? BuildBadgeTextureKey(ParsedSubMesh mesh)
    {
        var baseKey = !string.IsNullOrWhiteSpace(mesh.BadgeTexturePath) ? mesh.BadgeTexturePath : mesh.BadgeTextureName;
        var alphaKey = !string.IsNullOrWhiteSpace(mesh.BadgeAlphaTexturePath) ? mesh.BadgeAlphaTexturePath : mesh.BadgeAlphaTextureName;
        var rmaoKey = mesh.BadgeRmaoTexturePath;
        var nrmlKey = mesh.BadgeNormalTexturePath;
        var hasBase = !string.IsNullOrWhiteSpace(baseKey);
        var hasAlpha = !string.IsNullOrWhiteSpace(alphaKey);
        var hasRmao = !string.IsNullOrWhiteSpace(rmaoKey);
        var hasNrml = !string.IsNullOrWhiteSpace(nrmlKey);
        var hasTint = mesh.BadgeTintRgb.HasValue;

        if (!hasBase && !hasAlpha && !hasRmao && !hasNrml)
            return null;

        if (hasBase && !hasAlpha && !hasRmao && !hasNrml && !hasTint)
            return baseKey;

        var parts = new List<string>(5);
        parts.Add(hasBase ? baseKey! : "chrome");
        if (hasAlpha) parts.Add($"a:{alphaKey}");
        if (hasRmao) parts.Add($"r:{rmaoKey}");
        if (hasNrml) parts.Add($"n:{nrmlKey}");
        if (hasTint) parts.Add($"t:{mesh.BadgeTintRgb!.Value:X6}");
        return string.Join('|', parts);
    }

    internal static uint? TryExtractMtprTintRgb(ReadOnlySpan<byte> matIBytes)
    {
        ReadOnlySpan<byte> scan = matIBytes;
        if (GrubContainer.IsGrub(matIBytes))
        {
            try
            {
                var inner = GrubContainer.Parse(matIBytes.ToArray());
                var mtpr = inner.GetBlobs("MTPR").FirstOrDefault();
                if (mtpr is not null)
                    scan = mtpr.GetDataSpan(inner.RawData);
            }
            catch
            {
                // 回退直接扫描原始 MatI 字节
            }
        }

        ReadOnlySpan<byte> sig = [0x03, 0x04, 0xB6, 0x46, 0xA9, 0x53];
        var idx = scan.IndexOf(sig);
        while (idx >= 0)
        {
            var floatOff = idx + 28;
            if (floatOff + 16 <= scan.Length)
            {
                var r = BinaryPrimitives.ReadSingleLittleEndian(scan[floatOff..]);
                var g = BinaryPrimitives.ReadSingleLittleEndian(scan[(floatOff + 4)..]);
                var b = BinaryPrimitives.ReadSingleLittleEndian(scan[(floatOff + 8)..]);
                var a = BinaryPrimitives.ReadSingleLittleEndian(scan[(floatOff + 12)..]);
                if (float.IsFinite(r) && float.IsFinite(g) && float.IsFinite(b) && float.IsFinite(a)
                    && r >= 0f && r <= 1.5f && g >= 0f && g <= 1.5f && b >= 0f && b <= 1.5f && a >= 0.01f)
                {
                    return ((uint)LinearToSrgbByte(r) << 16)
                           | ((uint)LinearToSrgbByte(g) << 8)
                           | LinearToSrgbByte(b);
                }
            }

            var nextStart = idx + sig.Length;
            if (nextStart >= scan.Length) break;
            var rel = scan[nextStart..].IndexOf(sig);
            idx = rel < 0 ? -1 : nextStart + rel;
        }

        return null;
    }

    private static byte LinearToSrgbByte(float v)
    {
        var c = Math.Clamp(v, 0f, 1f);
        var s = c <= 0.0031308f ? 12.92f * c : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(s * 255f), 0, 255);
    }

    private static string NormalizeRelativeTexturePath(string pathWithBackslashes)
    {
        var p = pathWithBackslashes.Replace('\\', '/').TrimStart('/');
        string[] prefixes =
        [
            "game:/media/cars/_library/textures/",
            "media/cars/_library/textures/",
            "game:/media/cars/",
            "media/cars/",
            "_library/textures/",
        ];
        foreach (var prefix in prefixes)
        {
            var idx = p.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                p = p[(idx + prefix.Length)..];
                break;
            }
        }
        return p.TrimStart('/');
    }

    private static bool IsBadgeFolderPath(string pathWithBackslashes) =>
        pathWithBackslashes.Contains(@"\mfr\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_model\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_plates\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_trimlevel\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\mfr_partsbrands\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\amw_badges\swatches\", StringComparison.OrdinalIgnoreCase);

    private static bool IsSymbolsFolderPath(string pathWithBackslashes) =>
        pathWithBackslashes.Contains(@"\symbols\swatches\", StringComparison.OrdinalIgnoreCase);

    private static bool IsExcludedDetailFolderPath(string pathWithBackslashes) =>
        pathWithBackslashes.Contains(@"\screws\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\geometricpatterns\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\plastic\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\grilles\swatches\", StringComparison.OrdinalIgnoreCase)
        || pathWithBackslashes.Contains(@"\fabric\swatches\", StringComparison.OrdinalIgnoreCase);

    private static bool IsBadgeNamedMaterial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var n = name.ToLowerInvariant();
        if (n.Contains("valve_cap") || n.Contains("valvecap")) return false;
        return n.Contains("centercap")
               || n.Contains("center_cap")
               || n.Contains("hubcap")
               || n.Contains("wheel_cap")
               || n.Contains("wheel_logo")
               || n.Contains("wheel_badge")
               || n.Contains("wheel_emblem")
               || n.Contains("car_badge")
               || n.Contains("emblem")
               || n.Contains("mfr_logo");
    }

    private static bool IsNonBodySecondaryPaintPart(string sourceName, string materialName)
    {
        var file = Path.GetFileName(sourceName ?? string.Empty).ToLowerInvariant();
        if (file.Contains("suspension")
            || file.Contains("controlarm")
            || file.Contains("spring")
            || file.Contains("strut")
            || file.Contains("undercarriage")
            || file.Contains("chassis")
            || file.Contains("engine")
            || file.Contains("wheel")
            || file.Contains("rotor")
            || file.Contains("caliper")
            || file.Contains("interior")
            || file.Contains("trunkbay")
            || file.Contains("enginebay")
            || file.Contains("hoodliner")
            || file.Contains("trunkliner")
            || file.Contains("doorsill")
            || file.Contains("doorjamb"))
        {
            return true;
        }

        var mat = (materialName ?? string.Empty).ToLowerInvariant();
        return mat.Contains("hood_pin") || mat.Contains("blackglass");
    }

    private static MaterialRole RefineRoleByShader(
        string ascii,
        string sourceName,
        string materialName,
        MaterialRole nameRole)
    {
        var match = MaterialBinPathRegex.Match(ascii);
        if (!match.Success)
            return nameRole;

        var shader = match.Groups[1].Value.Replace('\\', '/').ToLowerInvariant();

        // 主车身漆与基础涂装着色器：权威判定为 BodyPaint（保留已有 BodyLivery 语义），
        // 避免艺术家自定义材质名（如 car_paint / backfacinggeo / polarsilver / paint / bumperF_a_LODS0）漏接车身涂装。
        if (shader.EndsWith("/carpaint.materialbin", StringComparison.Ordinal)
            || shader.Equals("carpaint.materialbin", StringComparison.Ordinal)
            || shader.EndsWith("/trafficcarpaint.materialbin", StringComparison.Ordinal)
            || shader.EndsWith("_baselivery.materialbin", StringComparison.Ordinal))
        {
            return nameRole == MaterialRole.BodyLivery ? MaterialRole.BodyLivery : MaterialRole.BodyPaint;
        }

        // 第二漆组着色器（如可喷漆硬顶、尾翼、侧裙、双色车身等）：排除底盘/悬架/机舱等非外板件后归为 BodyPaint。
        if (shader.EndsWith("/carpaint_secondary.materialbin", StringComparison.Ordinal)
            || shader.Equals("carpaint_secondary.materialbin", StringComparison.Ordinal))
        {
            if (nameRole is MaterialRole.BodyPaint or MaterialRole.BodyLivery)
                return nameRole;
            if (!IsNonBodySecondaryPaintPart(sourceName, materialName))
                return MaterialRole.BodyPaint;
            return nameRole;
        }

        // 车窗玻璃着色器（可承接车窗 Plane 1 涂装）：修复 Material__221 / clr_gls / Label_CH1 等命名导致的漏窗贴图。
        if (shader.EndsWith("/glass_windshield.materialbin", StringComparison.Ordinal)
            || shader.EndsWith("/glass_window_side.materialbin", StringComparison.Ordinal)
            || shader.EndsWith("/glass_window_rear.materialbin", StringComparison.Ordinal)
            || shader.EndsWith("/glass_window_limotint.materialbin", StringComparison.Ordinal))
        {
            return MaterialRole.Glass;
        }

        return nameRole;
    }

    private static List<ParsedMaterial> ParseMaterials(GrubContainer grub, ReadOnlySpan<byte> raw, string sourceName)
    {
        var list = new List<ParsedMaterial>();
        var idx = 0;
        foreach (var blob in grub.GetBlobs("MatI"))
        {
            var id = (int)(blob.TryGetId(raw) ?? (uint)idx);
            var name = blob.TryGetName(raw) ?? $"Material_{id}";
            string? badgeTex = null;
            string? badgeAlphaTex = null;
            string? badgeTexPath = null;
            string? badgeAlphaPath = null;
            string? badgeRmaoPath = null;
            string? badgeNormalPath = null;
            uint? badgeTintRgb = null;

            var blobData = blob.GetDataSpan(raw);
            var ascii = Encoding.ASCII.GetString(blobData);
            var role = RefineRoleByShader(ascii, sourceName, name, ClassifyMaterial(name));
            var normalized = ascii.Replace('/', '\\');
            var isExplicitBadgeShader = ascii.Contains("mfr_badge", StringComparison.OrdinalIgnoreCase)
                                        || ascii.Contains("mfr_wheel_badge", StringComparison.OrdinalIgnoreCase);
            var hasBadgeFolder = IsBadgeFolderPath(normalized);
            var hasSymbolsFolder = IsSymbolsFolderPath(normalized);
            var isBadgeNamed = IsBadgeNamedMaterial(name);

            // 车身车漆与涂装材质始终优先受保护，禁止被徽标扫描规则覆写为 Badge
            var shouldSkipForPaint = role is (MaterialRole.BodyPaint or MaterialRole.BodyLivery);
            var shouldScan = !shouldSkipForPaint && (
                isExplicitBadgeShader
                || hasBadgeFolder
                || (hasSymbolsFolder && (isBadgeNamed
                                         || ascii.Contains("wheelpaint_ch1", StringComparison.OrdinalIgnoreCase)
                                         || ascii.Contains("detail_metallic_ch1", StringComparison.OrdinalIgnoreCase)
                                         || ascii.Contains("paintedmetal_ch1", StringComparison.OrdinalIgnoreCase)
                                         || ascii.Contains("label_", StringComparison.OrdinalIgnoreCase))));

            if (shouldScan)
            {
                string? badgeBasePath = null;
                string? surfaceBasePath = null;
                string? foundAlphaPath = null;
                string? foundRmaoPath = null;
                string? foundNormalPath = null;

                foreach (Match match in SwatchbinPathRegex.Matches(ascii))
                {
                    var rawPath = match.Groups[1].Value.Replace('/', '\\');
                    var fileName = Path.GetFileName(rawPath);
                    if (string.IsNullOrWhiteSpace(fileName)) continue;
                    if (fileName.Contains("flat_texture", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsExcludedDetailFolderPath(rawPath)) continue;

                    var relPath = NormalizeRelativeTexturePath(rawPath);
                    var fn = fileName.ToLowerInvariant();
                    var inBadgeOrSymbols = IsBadgeFolderPath(rawPath) || IsSymbolsFolderPath(rawPath);

                    var isNormal = fn.Contains("_nrml_") || fn.Contains("_normal_") || fn.Contains("_nrm_");
                    var isRmao = fn.Contains("_rmao_") || fn.Contains("_glos_");
                    var isMask = (fn.Contains("_alpha_") || fn.Contains("_opac_") || fn.Contains("_mask_"))
                                 && !fn.Contains("basecoloralpha");
                    var isColor = !isNormal && !isRmao && !isMask
                                  && !fn.Contains("_rough") && !fn.Contains("_metal") && !fn.Contains("_ao_")
                                  && (fn.Contains("basecolor")
                                      || fn.Contains("_diff")
                                      || fn.Contains("_albedo")
                                      || fn.Contains("_col_")
                                      || fn.Contains("_color")
                                      || fn.Contains("_bc_"));

                    if (inBadgeOrSymbols)
                    {
                        if (badgeBasePath is null && isColor)
                            badgeBasePath = relPath;
                        else if (foundAlphaPath is null && isMask)
                            foundAlphaPath = relPath;
                        else if (foundRmaoPath is null && isRmao)
                            foundRmaoPath = relPath;
                        else if (foundNormalPath is null && isNormal)
                            foundNormalPath = relPath;
                    }
                    else if (surfaceBasePath is null && (isColor || fn.Contains("_chrome_")))
                    {
                        surfaceBasePath = relPath;
                    }
                }

                if (badgeBasePath is not null)
                {
                    badgeTexPath = badgeBasePath;
                    badgeTex = Path.GetFileName(badgeBasePath);
                    badgeAlphaPath = foundAlphaPath;
                    badgeAlphaTex = foundAlphaPath is null ? null : Path.GetFileName(foundAlphaPath);
                    badgeRmaoPath = foundRmaoPath;
                    badgeNormalPath = foundNormalPath;
                    badgeTintRgb = TryExtractMtprTintRgb(blobData);
                    role = MaterialRole.Badge;
                }
                else if (foundAlphaPath is not null)
                {
                    badgeTexPath = surfaceBasePath;
                    badgeTex = surfaceBasePath is null ? null : Path.GetFileName(surfaceBasePath);
                    badgeAlphaPath = foundAlphaPath;
                    badgeAlphaTex = Path.GetFileName(foundAlphaPath);
                    badgeRmaoPath = foundRmaoPath;
                    badgeNormalPath = foundNormalPath;
                    badgeTintRgb = TryExtractMtprTintRgb(blobData);
                    role = MaterialRole.Badge;
                }
                else if ((foundRmaoPath is not null || foundNormalPath is not null)
                         && (isExplicitBadgeShader || hasBadgeFolder))
                {
                    badgeTexPath = surfaceBasePath;
                    badgeTex = surfaceBasePath is null ? null : Path.GetFileName(surfaceBasePath);
                    badgeRmaoPath = foundRmaoPath;
                    badgeNormalPath = foundNormalPath;
                    badgeTintRgb = TryExtractMtprTintRgb(blobData);
                    role = MaterialRole.Badge;
                }
            }

            list.Add(new ParsedMaterial(
                id,
                name,
                role,
                badgeTex,
                badgeAlphaTex,
                badgeTexPath,
                badgeAlphaPath,
                badgeRmaoPath,
                badgeNormalPath,
                badgeTintRgb));
            idx++;
        }

        return list;
    }

    private static Dictionary<int, VLayout> ParseVertexLayouts(GrubContainer grub, ReadOnlySpan<byte> raw)
    {
        var result = new Dictionary<int, VLayout>();
        var fallbackId = 0;

        foreach (var blob in grub.GetBlobs("VLay"))
        {
            var id = (int)(blob.TryGetId(raw) ?? (uint)fallbackId);
            fallbackId++;

            var data = blob.GetDataSpan(raw);
            if (data.Length < 4) continue;

            var pos = 0;
            var semCount = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
            pos += 2;
            var semNames = new List<string>(semCount);
            for (var s = 0; s < semCount; s++)
            {
                if (pos + 4 > data.Length) break;
                var len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
                pos += 4;
                if (len < 0 || pos + len > data.Length) break;
                semNames.Add(Encoding.ASCII.GetString(data.Slice(pos, len)).TrimEnd('\0'));
                pos += len;
            }

            if (pos + 2 > data.Length) continue;
            var elemCount = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
            pos += 2;

            var elements = new List<VLayoutElement>(elemCount);
            var slotOffsets = new Dictionary<int, int>();

            for (var e = 0; e < elemCount; e++)
            {
                if (pos + 20 > data.Length) break;
                var nameIdx = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
                var semIdx = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
                var inputSlot = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]);
                var dxgi = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 8)..]);
                var aligned = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 12)..]);
                // data[pos + 16..20] 为 slotClass / instanceStep
                pos += 20;

                var semName = nameIdx < semNames.Count ? semNames[nameIdx] : "UNKNOWN";
                var currentOffset = slotOffsets.GetValueOrDefault(inputSlot, 0);
                var elemOffset = aligned == uint.MaxValue ? currentOffset : (int)aligned;

                elements.Add(new VLayoutElement(semName, semIdx, inputSlot, dxgi, elemOffset));
                slotOffsets[inputSlot] = elemOffset + DxgiByteSize(dxgi);
            }

            result[id] = new VLayout(id, elements);
        }

        return result;
    }

    private static Dictionary<int, RawBuffer> ParseBuffers(GrubContainer grub, ReadOnlySpan<byte> raw, string tag)
    {
        var result = new Dictionary<int, RawBuffer>();
        var fallbackId = 0;

        foreach (var blob in grub.GetBlobs(tag))
        {
            var id = (int)(blob.TryGetId(raw) ?? (uint)fallbackId);
            fallbackId++;

            var data = blob.GetDataSpan(raw);
            if (data.Length < 16) continue;

            var count = BinaryPrimitives.ReadUInt32LittleEndian(data[0..]);
            var byteSize = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            var stride = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
            var dxgi = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
            if (16L + byteSize > data.Length) continue;

            var payload = data.Slice(16, (int)byteSize).ToArray();
            result[id] = new RawBuffer(id, count, stride, dxgi, payload);
        }

        return result;
    }

    public static MaterialRole ClassifyMaterial(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return MaterialRole.Other;
        var n = name.ToLowerInvariant();
        if (n.Contains("livery")) return MaterialRole.BodyLivery;
        if (n.Contains("carpaint") || n.Contains("car_paint")) return MaterialRole.BodyPaint;

        // 仅按 '|' 前的主材质名分类，防止 '|steeringwheel_a' 等部件后缀误触发 'wheel' → Rim
        var pipeIdx = n.IndexOf('|');
        var primary = pipeIdx >= 0 ? n[..pipeIdx] : n;

        if (primary.Contains("glass") || primary.Contains("gls_") || primary.Contains("windshield") || primary.Contains("windsheild") || primary.Contains("window")) return MaterialRole.Glass;
        if (primary.Contains("chrome")) return MaterialRole.Chrome;
        if (primary.Contains("tire") || primary.Contains("tyre") || primary.Contains("rubber") || primary.Contains("tread") || primary.Contains("scaling_text") || primary.Contains("sidewall")) return MaterialRole.Tire;
        if (primary.Contains("leather") || primary.Contains("fabric") || primary.Contains("carpet") || primary.Contains("alcantara") ||
            primary.Contains("suede") || primary.Contains("stitch") || primary.Contains("interior") || primary.Contains("speaker") ||
            primary.Contains("seat") || primary.Contains("dash"))
            return MaterialRole.Interior;
        if (primary.Contains("plastic") || primary.Contains("carbon") || primary.Contains("grille") || primary.Contains("grill") ||
            primary.Contains("trim") || primary.Contains("painted_metal") || primary.Contains("undercarriage") ||
            primary.Contains("frame") || primary.Contains("backfacing") || primary.Contains("backface"))
            return MaterialRole.Trim;
        if (primary.Contains("rotor"))
            return MaterialRole.BrakeRotor;
        if (primary.Contains("caliper"))
            return MaterialRole.BrakeCaliper;
        if (primary.Contains("wheellip") || primary.Contains("rim_lip") ||
            primary == "lip" || primary.EndsWith("_lip") || primary.StartsWith("lip_") ||
            primary.Contains("lug") || primary.Contains("bolt"))
            return MaterialRole.RimLip;
        if (primary.Contains("barrel") || primary.Contains("rim_inner") ||
            primary.Contains("wheel_inner") || primary.Contains("drum"))
            return MaterialRole.RimInner;
        if (primary.Contains("rim") ||
            (primary.Contains("wheel") && !primary.Contains("steeringwheel")) ||
            primary.Contains("hub"))
            return MaterialRole.Rim;
        if (primary.Contains("light") || primary.Contains("lamp") || primary.Contains("emit") || primary.Contains("bulb") || primary.Contains("digitalgauge")) return MaterialRole.Light;
        return MaterialRole.Other;
    }

    private static bool IsLod0(byte lodStart, string name)
    {
        if (name.Contains("__SLOD", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.Contains("_LODS0", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("_LOD0", StringComparison.OrdinalIgnoreCase))
            return true;

        return lodStart == 0;
    }

    private static int DxgiByteSize(uint format) => format switch
    {
        2 => 16,  // R32G32B32A32_FLOAT
        6 => 12,  // R32G32B32_FLOAT
        10 => 8,  // R16G16B16A16_FLOAT
        13 => 8,  // R16G16B16A16_SNORM
        16 => 8,  // R32G32_FLOAT
        24 => 4,  // R10G10B10A2_UNORM
        28 => 4,  // R8G8B8A8_UNORM
        34 => 4,  // R16G16_FLOAT
        35 => 4,  // R16G16_UNORM
        37 => 4,  // R16G16_SNORM
        42 => 4,  // R32_UINT
        57 => 2,  // R16_UINT
        87 => 4,  // B8G8R8A8_UNORM
        _ => 4,
    };

    private static float ReadSnorm16(ReadOnlySpan<byte> s) =>
        Math.Max(BinaryPrimitives.ReadInt16LittleEndian(s) / 32767f, -1f);

    private static Vector3 ReadVec3(ReadOnlySpan<byte> s) => new(
        BinaryPrimitives.ReadSingleLittleEndian(s[0..]),
        BinaryPrimitives.ReadSingleLittleEndian(s[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(s[8..]));

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool IsFinite(Vector2 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y);
}
