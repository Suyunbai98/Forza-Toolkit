using System.IO.Compression;
using FH6Manager.Core.Thumbnails;
using FH6Manager.Render.Livery;
using FH6Manager.Render.Models;
using SkiaSharp;

namespace FH6Manager.Render.Baking;

public sealed record BakedAtlasResult(
    int Width,
    int Height,
    byte[] BodyPng,
    byte[] GlassPng,
    int LayersDrawn,
    int FallbackRects,
    long ElapsedMs);

/// <summary>
/// 单车型的解码后 LiveryMasks Alpha 遮罩缓存：同车切换不同涂装时复用已解码的 BC4 遮罩图，
/// 避免反复解包与重复解码同一份 swatchbin。
/// </summary>
public sealed class CarZoneMaskCache : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SKBitmap?> _masks = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public string CarZipPath { get; }
    public long FileLength { get; }
    public long LastWriteUtcTicks { get; }

    public CarZoneMaskCache(string carZipPath, long fileLength, long lastWriteUtcTicks)
    {
        CarZipPath = carZipPath;
        FileLength = fileLength;
        LastWriteUtcTicks = lastWriteUtcTicks;
    }

    public bool Matches(string carZipPath, long fileLength, long lastWriteUtcTicks) =>
        string.Equals(CarZipPath, carZipPath, StringComparison.OrdinalIgnoreCase) &&
        FileLength == fileLength &&
        LastWriteUtcTicks == lastWriteUtcTicks;

    public int CachedEntryCount
    {
        get
        {
            lock (_gate) return _masks.Count;
        }
    }

    internal SKBitmap? GetOrLoad(ZipArchive zip, string swatchFile, bool isGlassPlane)
    {
        var key = isGlassPlane ? swatchFile + "|1" : swatchFile + "|0";
        lock (_gate)
        {
            if (_disposed) return null;
            if (_masks.TryGetValue(key, out var cached))
                return cached;

            var loaded = LiveryPreviewBaker.TryLoadZoneMaskAlpha(zip, swatchFile, isGlassPlane);
            _masks[key] = loaded;
            return loaded;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var bmp in _masks.Values)
                bmp?.Dispose();
            _masks.Clear();
        }
    }
}

/// <summary>
/// SkiaSharp 后台双平面烘焙器（正方形 Plane 0 车身 & Plane 1 车窗）：
/// - Plane 0 映射逻辑 x ∈ [-1024, 0], y ∈ [-512, +512] -> [0..size, 0..size]
/// - Plane 1 映射逻辑 x ∈ [0, +1024], y ∈ [-512, +512] -> [0..size, 0..size]
/// - 配合 LiveryMasks/*.swatchbin 用 SKBlendMode.DstIn 精准裁剪分区边缘；
/// - 遇 Mask 图层用 SKBlendMode.DstOut 镂空，透出底层 3D 车漆。
/// </summary>
public static class LiveryPreviewBaker
{
    private static readonly SKPngEncoderOptions FastPng = new(SKPngEncoderFilterFlags.None, zLibLevel: 1);

    private static readonly (int ZoneIndex, string MaskName, string SwatchFile)[] BodyZones =
    [
        (0, "Front", "front"),
        (1, "Back", "back"),
        (2, "Top", "top"),
        (3, "Left", "left"),
        (4, "Right", "right"),
        (5, "Wing", "wing"),
    ];

    private static readonly (int ZoneIndex, string MaskName, string SwatchFile)[] GlassZones =
    [
        (6, "Glass_Front", "glass_Front"),
        (7, "Glass_Back", "glass_Back"),
        (8, "Glass_Top", "glass_Top"),
        (9, "Glass_Left", "glass_Left"),
        (10, "Glass_Right", "glass_Right"),
    ];

    private static readonly SKRect FallbackRect = new(-64f, -64f, 64f, 64f);

    public static BakedAtlasResult Bake(
        LiveryDetailDocument livery,
        LiveryMasksDefinition? masks,
        VinylMeshLibrary? vinyls,
        int size = 2048,
        string? carZipPath = null,
        CancellationToken cancellationToken = default,
        CarZoneMaskCache? maskCache = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var dim = Math.Clamp(size, 256, 4096);

        var hasBodyLayers = HasAnyValidLayers(livery, masks, BodyZones);
        var hasGlassLayers = HasAnyValidLayers(livery, masks, GlassZones);

        byte[] bodyPng = [];
        byte[] glassPng = [];
        int bodyDrawn = 0, bodyFallback = 0;
        int glassDrawn = 0, glassFallback = 0;

        if (hasBodyLayers && hasGlassLayers)
        {
            // 机身与车窗均有图层时双核并行烘焙（各自持有独立只读 ZipArchive，避免非线程安全访问）。
            Parallel.Invoke(
                new ParallelOptions { CancellationToken = cancellationToken },
                () => bodyPng = BakePlaneWithOptionalZip(livery, masks, vinyls, carZipPath, maskCache, BodyZones, dim, isGlassPlane: false, out bodyDrawn, out bodyFallback, cancellationToken),
                () => glassPng = BakePlaneWithOptionalZip(livery, masks, vinyls, carZipPath, maskCache, GlassZones, dim, isGlassPlane: true, out glassDrawn, out glassFallback, cancellationToken));
        }
        else if (hasBodyLayers)
        {
            bodyPng = BakePlaneWithOptionalZip(livery, masks, vinyls, carZipPath, maskCache, BodyZones, dim, isGlassPlane: false, out bodyDrawn, out bodyFallback, cancellationToken);
        }
        else if (hasGlassLayers)
        {
            glassPng = BakePlaneWithOptionalZip(livery, masks, vinyls, carZipPath, maskCache, GlassZones, dim, isGlassPlane: true, out glassDrawn, out glassFallback, cancellationToken);
        }

        sw.Stop();
        return new BakedAtlasResult(dim, dim, bodyPng, glassPng, bodyDrawn + glassDrawn, bodyFallback + glassFallback, sw.ElapsedMilliseconds);
    }

    private static bool HasAnyValidLayers(
        LiveryDetailDocument livery,
        LiveryMasksDefinition? masks,
        (int ZoneIndex, string MaskName, string SwatchFile)[] zones)
    {
        foreach (var (zoneIndex, maskName, _) in zones)
        {
            if (masks is not null && masks.TryGetZone(maskName, out var zone) && !zone.Valid)
                continue;
            if (livery.FlattenZone(zoneIndex).Count > 0)
                return true;
        }
        return false;
    }

    private static byte[] BakePlaneWithOptionalZip(
        LiveryDetailDocument livery,
        LiveryMasksDefinition? masks,
        VinylMeshLibrary? vinyls,
        string? carZipPath,
        CarZoneMaskCache? maskCache,
        (int ZoneIndex, string MaskName, string SwatchFile)[] zones,
        int size,
        bool isGlassPlane,
        out int layersDrawn,
        out int fallbackRects,
        CancellationToken cancellationToken)
    {
        layersDrawn = 0;
        fallbackRects = 0;
        using var zip = !string.IsNullOrWhiteSpace(carZipPath) && File.Exists(carZipPath)
            ? ZipFile.OpenRead(carZipPath)
            : null;
        return BakePlane(livery, masks, vinyls, zip, maskCache, zones, size, isGlassPlane, ref layersDrawn, ref fallbackRects, cancellationToken);
    }

    private static byte[] BakePlane(
        LiveryDetailDocument livery,
        LiveryMasksDefinition? masks,
        VinylMeshLibrary? vinyls,
        ZipArchive? carZip,
        CarZoneMaskCache? maskCache,
        (int ZoneIndex, string MaskName, string SwatchFile)[] zones,
        int size,
        bool isGlassPlane,
        ref int layersDrawn,
        ref int fallbackRects,
        CancellationToken cancellationToken)
    {
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info)
            ?? throw new OutOfMemoryException("无法分配 Skia 烘焙画布，请尝试降低 3D 预览分辨率。");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);

        var scale = size / 1024f;
        var xOffset = isGlassPlane ? 0f : 1024f;

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
        };
        using var decalPaint = new SKPaint
        {
            IsAntialias = true,
        };
        using var maskPaint = new SKPaint
        {
            BlendMode = SKBlendMode.DstIn,
            IsAntialias = true,
        };
        var linearSampling = new SKSamplingOptions(SKFilterMode.Linear);
        var decalSampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        // 复用单张临时分区画布（按需懒创建）与渐变色桶缓冲，消除每分区 64 MB 分配及热循环小数组 GC 压力。
        SKSurface? zoneSurface = null;
        Dictionary<int, SKColor[]>? gradColorPool = null;
        try
        {
            foreach (var (zoneIndex, maskName, swatchFile) in zones)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var layers = livery.FlattenZone(zoneIndex);
                if (layers.Count == 0) continue;

                if (masks is not null && masks.TryGetZone(maskName, out var zone) && !zone.Valid)
                    continue;

                zoneSurface ??= SKSurface.Create(info)
                    ?? throw new OutOfMemoryException("无法分配 Skia 烘焙画布，请尝试降低 3D 预览分辨率。");
                var zc = zoneSurface.Canvas;
                zc.Clear(SKColors.Transparent);

                var zoneRootRot = zoneIndex >= 0 && zoneIndex < livery.Zones.Count
                    ? livery.Zones[zoneIndex].RotationDeg
                    : 0f;
                var zoneTransform = BuildZoneMatrix(masks, maskName, zoneRootRot, xOffset, scale, size);
                zc.Save();
                zc.Concat(in zoneTransform);

                foreach (var layer in layers)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var layerColor = new SKColor(layer.Color.R, layer.Color.G, layer.Color.B, layer.Color.A);
                    var blendMode = layer.IsMask ? SKBlendMode.DstOut : SKBlendMode.SrcOver;

                    var m = layer.Transform;
                    // 画布为 Y-down，逻辑 Y 向上，翻转平移与旋转符号
                    var skm = new SKMatrix(
                        m.M11, -m.M21, m.M31,
                        -m.M12, m.M22, -m.M32,
                        0f, 0f, 1f);

                    zc.Save();
                    zc.Concat(in skm);

                    if (VinylMeshLibrary.IsRasterDecal(layer.ShapeId))
                    {
                        var decal = vinyls?.TryGetDecal(layer.ShapeId);
                        if (decal is not null)
                        {
                            decalPaint.BlendMode = blendMode;
                            SKColorFilter? cf = null;
                            if (layerColor != SKColors.White)
                            {
                                cf = SKColorFilter.CreateBlendMode(layerColor, SKBlendMode.Modulate);
                                decalPaint.ColorFilter = cf;
                            }
                            try
                            {
                                zc.DrawImage(decal.Image, decal.LocalBounds, decalSampling, decalPaint);
                            }
                            finally
                            {
                                decalPaint.ColorFilter = null;
                                cf?.Dispose();
                            }
                        }
                        else
                        {
                            fallbackRects++;
                        }
                    }
                    else
                    {
                        paint.Color = layerColor;
                        paint.BlendMode = blendMode;

                        if (vinyls is null)
                        {
                            zc.DrawRect(FallbackRect, paint);
                            fallbackRects++;
                        }
                        else
                        {
                            var shape = vinyls.TryGet(layer.ShapeId);
                            if (shape is null)
                            {
                                fallbackRects++;
                            }
                            else if (shape.IsGradient)
                            {
                                var pts = shape.GradientPoints!;
                                var alphas = shape.GradientAlphas!;
                                gradColorPool ??= new Dictionary<int, SKColor[]>(4);
                                if (!gradColorPool.TryGetValue(pts.Length, out var cols))
                                {
                                    cols = new SKColor[pts.Length];
                                    gradColorPool[pts.Length] = cols;
                                }
                                for (var ci = 0; ci < pts.Length; ci++)
                                {
                                    var a = (byte)((layer.Color.A * alphas[ci] + 127) / 255);
                                    cols[ci] = new SKColor(layer.Color.R, layer.Color.G, layer.Color.B, a);
                                }

                                using var verts = SKVertices.CreateCopy(
                                    SKVertexMode.Triangles,
                                    pts,
                                    texs: null,
                                    cols,
                                    shape.GradientIndices);
                                zc.DrawVertices(verts, SKBlendMode.Dst, paint);
                            }
                            else if (shape.Path is not null)
                            {
                                zc.DrawPath(shape.Path, paint);
                            }
                        }
                    }

                    zc.Restore();
                    layersDrawn++;
                }

                zc.Restore();

                // 用 LiveryMasks/*.swatchbin 精准裁剪分区边缘，防跨面溢出
                if (carZip is not null)
                {
                    if (maskCache is not null)
                    {
                        var cachedMask = maskCache.GetOrLoad(carZip, swatchFile, isGlassPlane);
                        if (cachedMask is not null)
                        {
                            using var maskImage = SKImage.FromBitmap(cachedMask);
                            var dest = new SKRect(0, 0, size, size);
                            zc.DrawImage(maskImage, dest, linearSampling, maskPaint);
                        }
                    }
                    else
                    {
                        using var maskBitmap = TryLoadZoneMaskAlpha(carZip, swatchFile, isGlassPlane);
                        if (maskBitmap is not null)
                        {
                            using var maskImage = SKImage.FromBitmap(maskBitmap);
                            var dest = new SKRect(0, 0, size, size);
                            zc.DrawImage(maskImage, dest, linearSampling, maskPaint);
                        }
                    }
                }

                using var zoneSnap = zoneSurface.Snapshot();
                canvas.DrawImage(zoneSnap, 0, 0);
            }
        }
        finally
        {
            zoneSurface?.Dispose();
        }

        using var snapshot = surface.Snapshot();
        using var pixmap = snapshot.PeekPixels()
            ?? throw new InvalidOperationException("Skia 无法锁定像素缓冲区。");
        using var wstream = new SKDynamicMemoryWStream();
        if (!pixmap.Encode(wstream, FastPng))
            throw new InvalidOperationException("Skia PNG 编码失败。");
        using var data = wstream.DetachAsData();
        return data.ToArray();
    }

    private static SKMatrix BuildZoneMatrix(LiveryMasksDefinition? masks, string maskName, float zoneRootRotationDeg, float xOffset, float scale, int size)
    {
        if (masks is null || !masks.TryGetZone(maskName, out var zone))
        {
            return SKMatrix.CreateTranslation(size * 0.5f, size * 0.5f)
                .PreConcat(SKMatrix.CreateScale(scale, scale));
        }

        var cx = (zone.OriginX + xOffset) * scale;
        var cy = (512f - zone.OriginY) * scale;
        var sx = (zone.XScale == 0f ? 1f : zone.XScale) * scale;
        var sy = (zone.YScale == 0f ? 1f : zone.YScale) * scale;

        var mat = SKMatrix.CreateTranslation(cx, cy);
        // FH6 的 C_livery 分区根组自身已携带旋转角度，仅当根组角度为 0 时才回退应用 Masks.xml 旋转，避免双重旋转。
        if (MathF.Abs(zoneRootRotationDeg) < 0.01f && MathF.Abs(zone.Rotation) > 0.01f)
            mat = mat.PreConcat(SKMatrix.CreateRotationDegrees(-zone.Rotation));
        return mat.PreConcat(SKMatrix.CreateScale(sx, sy));
    }

    internal static SKBitmap? TryLoadZoneMaskAlpha(ZipArchive zip, string swatchFile, bool isGlassPlane)
    {
        var entry = zip.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), $"LiveryMasks/{swatchFile}.swatchbin", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        try
        {
            var bytes = CarArchiveReader.ReadEntryBytes(entry);
            if (!BurGTexture.TryDecode(bytes, out var tex, out _) || tex is null)
                return null;

            var srcW = tex.Width;
            var srcH = tex.Height;
            var cropW = srcW >= 2048 ? 1024 : srcW;
            var cropX = srcW >= 2048 && isGlassPlane ? 1024 : 0;

            var bmp = new SKBitmap(new SKImageInfo(cropW, srcH, SKColorType.Rgba8888, SKAlphaType.Premul));
            try
            {
                using var pixmap = bmp.PeekPixels();
                if (pixmap is null)
                {
                    bmp.Dispose();
                    return null;
                }

                // 直接零拷贝写入 SKBitmap 原生像素缓冲，消除 4 MB uint[] + 4 MB byte[] LOH 分配。
                var src = tex.Bgra;
                var dst = pixmap.GetPixelSpan<uint>();
                for (var y = 0; y < srcH; y++)
                {
                    var srcRow = y * srcW;
                    var dstRow = y * cropW;
                    for (var x = 0; x < cropW; x++)
                    {
                        var a = src[(srcRow + cropX + x) * 4 + 2]; // BC4 解码到 RGB 通道
                        dst[dstRow + x] = ((uint)a << 24) | 0x00FFFFFFu;
                    }
                }
                return bmp;
            }
            catch
            {
                bmp.Dispose();
                throw;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}
