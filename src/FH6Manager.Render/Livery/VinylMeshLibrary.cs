using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using FH6Manager.Core.Thumbnails;
using FH6Manager.Render.IO;
using FH6Manager.Render.Models;
using SkiaSharp;

namespace FH6Manager.Render.Livery;

public sealed record VinylShapePath(
    string Name,
    SKPath? Path,
    SKPoint[]? GradientPoints = null,
    byte[]? GradientAlphas = null,
    ushort[]? GradientIndices = null) : IDisposable
{
    public bool IsGradient => GradientPoints is not null && GradientAlphas is not null;
    public void Dispose() => Path?.Dispose();
}

public sealed record VinylDecalSprite(string Name, SKImage Image, SKRect LocalBounds) : IDisposable
{
    public void Dispose() => Image.Dispose();
}

/// <summary>
/// 从游戏 media\Livery\Vinyls.zip 与 Decals.zip 按需解析 2D 拉花图元与品牌位图贴花：
/// - 剔除 alpha=0 的不可见边界占位三角（彻底消除字体四角飞点）；
/// - 实色矢量提取闭合外轮廓（EvenOdd）避免三角接缝裂纹；
/// - 渐变矢量保留顶点 alpha 供 SKCanvas.DrawVertices 柔化渲染；
/// - 0x8000 位图贴花（Decals.zip）预乘 alpha 后缓存为 SKImage。
/// </summary>
public sealed class VinylMeshLibrary : IDisposable
{
    public const float VinylUnitScale = 256.0f;

    private static readonly SKRect DefaultDecalBounds = new(-108f, -108f, 108f, 108f);

    private static readonly Dictionary<int, string> BucketPrefixes = new()
    {
        [1] = "A", [2] = "B", [3] = "C", [4] = "D", [5] = "E",
        [6] = "F", [7] = "G", [8] = "H", [9] = "I",
        [11] = "K", [12] = "L", [13] = "M", [14] = "N", [15] = "O",
        [16] = "P", [17] = "Q", [18] = "R", [19] = "S", [20] = "T",
        [21] = "U",
        [25] = "KK", [26] = "LL", [27] = "MM", [28] = "NN", [29] = "OO",
        [30] = "PP", [31] = "QQ", [32] = "RR", [33] = "SS", [34] = "TT",
        [35] = "UU", [36] = "VV", [37] = "WW", [38] = "XX",
    };

    private readonly ZipArchive _archive;
    private readonly ZipArchive? _decalArchive;
    private readonly Dictionary<string, ZipArchiveEntry> _entryByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, ZipArchiveEntry> _decalTexById = new();
    private readonly Dictionary<int, ZipArchiveEntry> _decalModelById = new();
    private readonly ConcurrentDictionary<ushort, VinylShapePath?> _cache = new();
    private readonly ConcurrentDictionary<int, VinylDecalSprite?> _decalCache = new();
    private readonly object _gate = new();

    public int EntryCount => _entryByName.Count;
    public int DecalEntryCount => _decalTexById.Count;

    public VinylMeshLibrary(string vinylsZipPath, string? decalsZipPath = null)
    {
        _archive = SharedFileAccess.OpenZipRead(vinylsZipPath);
        try
        {
            foreach (var e in _archive.Entries)
            {
                if (e.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase))
                    _entryByName[e.Name] = e;
            }

            decalsZipPath ??= Path.Combine(Path.GetDirectoryName(vinylsZipPath) ?? string.Empty, "Decals.zip");
            if (File.Exists(decalsZipPath))
            {
                _decalArchive = SharedFileAccess.OpenZipRead(decalsZipPath);
                foreach (var e in _decalArchive.Entries)
                {
                    var num = ParseDecalNumericId(e.Name);
                    if (num is null) continue;

                    if (e.FullName.EndsWith(".swatchbin", StringComparison.OrdinalIgnoreCase))
                        _decalTexById[num.Value] = e;
                    else if (e.FullName.EndsWith(".modelbin", StringComparison.OrdinalIgnoreCase))
                        _decalModelById[num.Value] = e;
                }
            }
        }
        catch
        {
            _decalArchive?.Dispose();
            _archive.Dispose();
            throw;
        }
    }

    public static VinylMeshLibrary? TryOpenFromMediaRoot(string mediaRoot)
    {
        var vinylsPath = Path.Combine(mediaRoot, "Livery", "Vinyls.zip");
        if (!File.Exists(vinylsPath)) return null;
        var decalsPath = Path.Combine(mediaRoot, "Livery", "Decals.zip");
        return new VinylMeshLibrary(vinylsPath, File.Exists(decalsPath) ? decalsPath : null);
    }

    public static bool IsRasterDecal(ushort shapeId) => (shapeId & 0x8000) != 0;

    public static string? ResolveEntryName(ushort shapeId)
    {
        if (IsRasterDecal(shapeId)) return null;
        if (shapeId == 2000) return "T_01.modelbin";
        if (shapeId == 3000) return "PP_01.modelbin";
        if (shapeId <= 0) return null;

        var bucket = shapeId / 100;
        var idx = shapeId % 100;
        if (idx <= 0) return null;

        if (bucket == 22) return $"U_{idx + 40:00}.modelbin";
        if (bucket == 23) return $"V_{idx:00}.modelbin";
        if (bucket == 24) return $"V_{idx + 50:00}.modelbin";

        return BucketPrefixes.TryGetValue(bucket, out var prefix)
            ? $"{prefix}_{idx:00}.modelbin"
            : null;
    }

    public VinylShapePath? TryGet(ushort shapeId)
    {
        if (IsRasterDecal(shapeId)) return null;

        lock (_gate)
        {
            if (_disposed) return null;
            if (_cache.TryGetValue(shapeId, out var cached))
                return cached;

            VinylShapePath? loaded = null;
            var entryName = ResolveEntryName(shapeId);
            if (entryName is not null && _entryByName.TryGetValue(entryName, out var entry))
                loaded = BuildPathFromEntry(entry);

            _cache[shapeId] = loaded;
            return loaded;
        }
    }

    public VinylDecalSprite? TryGetDecal(ushort shapeId)
    {
        var rawId = shapeId & 0x7FFF;

        lock (_gate)
        {
            if (_disposed) return null;
            if (_decalCache.TryGetValue(rawId, out var cached))
                return cached;

            VinylDecalSprite? loaded = null;
            if (_decalTexById.TryGetValue(rawId, out var texEntry))
                loaded = BuildDecalSprite(rawId, texEntry);

            _decalCache[rawId] = loaded;
            return loaded;
        }
    }

    private VinylDecalSprite? BuildDecalSprite(int rawId, ZipArchiveEntry texEntry)
    {
        try
        {
            var bytes = CarArchiveReader.ReadEntryBytes(texEntry);
            if (!BurGTexture.TryDecode(bytes, out var tex, out _) || tex is null || tex.Width <= 0 || tex.Height <= 0)
                return null;

            var src = tex.Bgra;
            var premul = new byte[src.Length];
            for (var i = 0; i + 3 < src.Length; i += 4)
            {
                var a = src[i + 3];
                if (a == 0)
                {
                    premul[i] = premul[i + 1] = premul[i + 2] = premul[i + 3] = 0;
                }
                else if (a == 255)
                {
                    premul[i] = src[i];
                    premul[i + 1] = src[i + 1];
                    premul[i + 2] = src[i + 2];
                    premul[i + 3] = 255;
                }
                else
                {
                    premul[i] = (byte)((src[i] * a + 127) / 255);
                    premul[i + 1] = (byte)((src[i + 1] * a + 127) / 255);
                    premul[i + 2] = (byte)((src[i + 2] * a + 127) / 255);
                    premul[i + 3] = a;
                }
            }

            using var bmp = new SKBitmap(new SKImageInfo(tex.Width, tex.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(premul, 0, bmp.GetPixels(), premul.Length);
            var img = SKImage.FromBitmap(bmp);
            if (img is null) return null;
            var bounds = TryReadDecalBounds(rawId) ?? DefaultDecalBounds;
            return new VinylDecalSprite($"decal{rawId}", img, bounds);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private SKRect? TryReadDecalBounds(int rawId)
    {
        if (!_decalModelById.TryGetValue(rawId, out var modelEntry))
            return null;

        try
        {
            var bytes = CarArchiveReader.ReadEntryBytes(modelEntry);
            var model = ModelBinParser.Parse(bytes, modelEntry.Name, lod0Only: false);
            var sub = model.SubMeshes.FirstOrDefault();
            if (sub is null || sub.Vertices.Length == 0) return null;

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (var v in sub.Vertices)
            {
                if (v.Position.X < minX) minX = v.Position.X;
                if (v.Position.X > maxX) maxX = v.Position.X;
                if (v.Position.Y < minY) minY = v.Position.Y;
                if (v.Position.Y > maxY) maxY = v.Position.Y;
            }

            if (minX >= maxX || minY >= maxY) return null;
            return new SKRect(minX * VinylUnitScale, -maxY * VinylUnitScale, maxX * VinylUnitScale, -minY * VinylUnitScale);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static VinylShapePath? BuildPathFromEntry(ZipArchiveEntry entry)
    {
        try
        {
            var bytes = CarArchiveReader.ReadEntryBytes(entry);
            var model = ModelBinParser.Parse(bytes, entry.Name, lod0Only: false);
            var sub = model.SubMeshes.FirstOrDefault();
            if (sub is null || sub.Vertices.Length == 0 || sub.Indices.Length < 3)
                return null;

            var name = Path.GetFileNameWithoutExtension(entry.Name);
            var visibleTris = new List<(uint I0, uint I1, uint I2)>(sub.Indices.Length / 3);
            var hasGradient = false;

            for (var i = 0; i + 2 < sub.Indices.Length; i += 3)
            {
                var i0 = sub.Indices[i];
                var i1 = sub.Indices[i + 1];
                var i2 = sub.Indices[i + 2];
                var v0 = sub.Vertices[i0];
                var v1 = sub.Vertices[i1];
                var v2 = sub.Vertices[i2];

                // 跳过 alpha=0 的不可见占位三角（消除字体四角飞点）
                if (v0.ColorAlpha == 0 && v1.ColorAlpha == 0 && v2.ColorAlpha == 0)
                    continue;

                var x0 = v0.Position.X * VinylUnitScale; var y0 = -v0.Position.Y * VinylUnitScale;
                var x1 = v1.Position.X * VinylUnitScale; var y1 = -v1.Position.Y * VinylUnitScale;
                var x2 = v2.Position.X * VinylUnitScale; var y2 = -v2.Position.Y * VinylUnitScale;
                var cross = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0);
                if (MathF.Abs(cross) < 1e-8f) continue;

                if (v0.ColorAlpha < 255 || v1.ColorAlpha < 255 || v2.ColorAlpha < 255)
                    hasGradient = true;

                visibleTris.Add((i0, i1, i2));
            }

            if (visibleTris.Count == 0)
                return null;

            if (hasGradient)
                return BuildGradientShape(name, sub, visibleTris);

            var path = TryBuildBoundaryContourPath(sub, visibleTris) ?? BuildTriangleFallbackPath(sub, visibleTris);
            return new VinylShapePath(name, path);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static VinylShapePath BuildGradientShape(string name, ParsedSubMesh sub, List<(uint I0, uint I1, uint I2)> tris)
    {
        var remap = new Dictionary<uint, int>();
        var points = new List<SKPoint>();
        var alphas = new List<byte>();
        var indices = new List<ushort>(tris.Count * 3);
        var useIndices = true;

        foreach (var (i0, i1, i2) in tris)
        {
            uint[] tri = [i0, i1, i2];
            foreach (var raw in tri)
            {
                if (!remap.TryGetValue(raw, out var idx))
                {
                    if (points.Count >= ushort.MaxValue)
                    {
                        useIndices = false;
                        break;
                    }
                    idx = points.Count;
                    remap[raw] = idx;
                    var v = sub.Vertices[raw];
                    points.Add(new SKPoint(v.Position.X * VinylUnitScale, -v.Position.Y * VinylUnitScale));
                    alphas.Add(v.ColorAlpha);
                }
                indices.Add((ushort)idx);
            }
            if (!useIndices) break;
        }

        if (useIndices)
            return new VinylShapePath(name, null, points.ToArray(), alphas.ToArray(), indices.ToArray());

        // 超出 ushort 索引上限时退回非索引展开
        var expPoints = new SKPoint[tris.Count * 3];
        var expAlphas = new byte[tris.Count * 3];
        var dst = 0;
        foreach (var (i0, i1, i2) in tris)
        {
            var v0 = sub.Vertices[i0];
            var v1 = sub.Vertices[i1];
            var v2 = sub.Vertices[i2];
            expPoints[dst] = new SKPoint(v0.Position.X * VinylUnitScale, -v0.Position.Y * VinylUnitScale);
            expAlphas[dst++] = v0.ColorAlpha;
            expPoints[dst] = new SKPoint(v1.Position.X * VinylUnitScale, -v1.Position.Y * VinylUnitScale);
            expAlphas[dst++] = v1.ColorAlpha;
            expPoints[dst] = new SKPoint(v2.Position.X * VinylUnitScale, -v2.Position.Y * VinylUnitScale);
            expAlphas[dst++] = v2.ColorAlpha;
        }
        return new VinylShapePath(name, null, expPoints, expAlphas, null);
    }

    private static SKPath? TryBuildBoundaryContourPath(ParsedSubMesh sub, List<(uint I0, uint I1, uint I2)> tris)
    {
        var keyToId = new Dictionary<(long X, long Y), int>();
        var idToPoint = new List<SKPoint>();

        int Intern(SKPoint p)
        {
            var key = ((long)Math.Round(p.X * 1024.0), (long)Math.Round(p.Y * 1024.0));
            if (keyToId.TryGetValue(key, out var existing))
                return existing;
            var id = idToPoint.Count;
            keyToId[key] = id;
            idToPoint.Add(p);
            return id;
        }

        var edgeCounts = new Dictionary<(int From, int To), int>();
        void AddDirectedEdge(int from, int to)
        {
            if (from == to) return;
            var rev = (to, from);
            if (edgeCounts.TryGetValue(rev, out var revCnt))
            {
                if (revCnt <= 1) edgeCounts.Remove(rev);
                else edgeCounts[rev] = revCnt - 1;
            }
            else
            {
                edgeCounts[(from, to)] = edgeCounts.GetValueOrDefault((from, to)) + 1;
            }
        }

        foreach (var (i0, i1, i2) in tris)
        {
            var p0 = new SKPoint(sub.Vertices[i0].Position.X * VinylUnitScale, -sub.Vertices[i0].Position.Y * VinylUnitScale);
            var p1 = new SKPoint(sub.Vertices[i1].Position.X * VinylUnitScale, -sub.Vertices[i1].Position.Y * VinylUnitScale);
            var p2 = new SKPoint(sub.Vertices[i2].Position.X * VinylUnitScale, -sub.Vertices[i2].Position.Y * VinylUnitScale);

            var cross = (p1.X - p0.X) * (p2.Y - p0.Y) - (p1.Y - p0.Y) * (p2.X - p0.X);
            if (cross < 0f) (p1, p2) = (p2, p1);

            var id0 = Intern(p0);
            var id1 = Intern(p1);
            var id2 = Intern(p2);
            AddDirectedEdge(id0, id1);
            AddDirectedEdge(id1, id2);
            AddDirectedEdge(id2, id0);
        }

        if (edgeCounts.Count == 0) return null;

        // 按起点邻接表串联闭合轮廓
        var outgoing = new Dictionary<int, List<int>>();
        foreach (var (edge, cnt) in edgeCounts)
        {
            if (!outgoing.TryGetValue(edge.From, out var list))
            {
                list = [];
                outgoing[edge.From] = list;
            }
            for (var k = 0; k < cnt; k++) list.Add(edge.To);
        }

        var path = new SKPath { FillType = SKPathFillType.EvenOdd };
        var loopCount = 0;
        foreach (var start in outgoing.Keys.ToList())
        {
            while (outgoing.TryGetValue(start, out var startNext) && startNext.Count > 0)
            {
                var firstNext = startNext[^1];
                startNext.RemoveAt(startNext.Count - 1);

                var loop = new List<int> { start };
                var cur = firstNext;
                var guard = edgeCounts.Count + 4;
                while (cur != start && guard-- > 0)
                {
                    loop.Add(cur);
                    if (!outgoing.TryGetValue(cur, out var nextList) || nextList.Count == 0)
                    {
                        path.Dispose();
                        return null; // 非流形/开放边，回退三角填充
                    }
                    cur = nextList[^1];
                    nextList.RemoveAt(nextList.Count - 1);
                }

                if (cur != start || loop.Count < 3)
                {
                    path.Dispose();
                    return null;
                }

                var pt0 = idToPoint[loop[0]];
                path.MoveTo(pt0);
                for (var k = 1; k < loop.Count; k++)
                    path.LineTo(idToPoint[loop[k]]);
                path.Close();
                loopCount++;
            }
        }

        if (loopCount == 0)
        {
            path.Dispose();
            return null;
        }
        return path;
    }

    private static SKPath BuildTriangleFallbackPath(ParsedSubMesh sub, List<(uint I0, uint I1, uint I2)> tris)
    {
        var path = new SKPath { FillType = SKPathFillType.Winding };
        foreach (var (i0, i1, i2) in tris)
        {
            var x0 = sub.Vertices[i0].Position.X * VinylUnitScale; var y0 = -sub.Vertices[i0].Position.Y * VinylUnitScale;
            var x1 = sub.Vertices[i1].Position.X * VinylUnitScale; var y1 = -sub.Vertices[i1].Position.Y * VinylUnitScale;
            var x2 = sub.Vertices[i2].Position.X * VinylUnitScale; var y2 = -sub.Vertices[i2].Position.Y * VinylUnitScale;

            var cross = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0);
            if (cross < 0f)
            {
                (x1, x2) = (x2, x1);
                (y1, y2) = (y2, y1);
            }

            path.MoveTo(x0, y0);
            path.LineTo(x1, y1);
            path.LineTo(x2, y2);
            path.Close();
        }
        return path;
    }

    private static int? ParseDecalNumericId(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (!stem.StartsWith("decal", StringComparison.OrdinalIgnoreCase)) return null;
        var digits = stem[5..];
        return int.TryParse(digits, out var id) ? id : null;
    }

    private volatile bool _disposed;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var item in _cache.Values)
                item?.Dispose();
            _cache.Clear();

            foreach (var decal in _decalCache.Values)
                decal?.Dispose();
            _decalCache.Clear();
        }
        _decalArchive?.Dispose();
        _archive.Dispose();
    }
}
