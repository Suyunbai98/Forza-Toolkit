using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图解码：普通 PNG/WebP 交给 SkiaSharp（先 SKCodec 头校验再解像素）；burG/BCXT 纹理先解成 BGRA。
/// 四层防线：
/// 1) 32 MB 源文件体积上限（读取前即按 FileInfo.Length 拒绝）；
/// 2) 单边 4096 / 16 MP 像素上限（大图查看器 8192 / 33 MP）；
/// 3) 全局统一 Skia 解码并发限流（低核数 1 路，多核 2~3 路）；
/// 4) 全程纯托管 BitmapSource.Create + Freeze（冷解码内存直出，PNG 缓存交由单线程异步写盘器落盘；
///    热缓存亦走 File.ReadAllBytes + Skia 解码，彻底消灭后台线程 WIC/COM 竞争与文件锁悬挂）。
/// </summary>
public static class ThumbnailLoader
{
    /// <summary>单张源文件体积上限（32 MB），读取前即按 FileInfo.Length 拒绝。</summary>
    public const long MaxSourceFileBytes = 32L * 1024 * 1024;

    /// <summary>单张热缓存 PNG 体积上限（8 MB）。</summary>
    public const long MaxCacheFileBytes = 8L * 1024 * 1024;

    /// <summary>缩略图默认单边与总像素上限（4096 / 16 MP，BGRA 约 64 MB）。</summary>
    public const int DefaultMaxEdge = 4096;
    public const long DefaultMaxPixels = 16_777_216;

    /// <summary>大图查看器放宽的单边与总像素上限（8192 / 33 MP）。</summary>
    public const int ViewerMaxEdge = 8192;
    public const long ViewerMaxPixels = 33_554_432;

    /// <summary>全局共享解码并发上限（<=4 线程为 1 路，多核 2~3 路，兼顾首屏速度与系统/游戏余量）。</summary>
    internal static int DecodeConcurrency =>
        Environment.ProcessorCount <= 4 ? 1 : Math.Clamp(Environment.ProcessorCount / 3, 2, 3);

    private static readonly SemaphoreSlim DecodeGate = new(DecodeConcurrency);

    public static BitmapSource? Load(
        string? path,
        int maxWidth = 640,
        int maxEdge = DefaultMaxEdge,
        long maxPixels = DefaultMaxPixels,
        bool useCache = true,
        CancellationToken cancellationToken = default) =>
        Load(path, out _, maxWidth, maxEdge, maxPixels, useCache, cancellationToken);

    internal static BitmapSource? Load(
        string? path,
        out bool cacheHit,
        int maxWidth = 640,
        int maxEdge = DefaultMaxEdge,
        long maxPixels = DefaultMaxPixels,
        bool useCache = true,
        CancellationToken cancellationToken = default)
    {
        cacheHit = false;
        if (string.IsNullOrWhiteSpace(path) || cancellationToken.IsCancellationRequested) return null;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxSourceFileBytes)
                return null;

            string? key = null;
            if (useCache)
                key = ThumbnailCache.Key(path, maxWidth);

            DecodeGate.Wait(cancellationToken);
            try
            {
                if (cancellationToken.IsCancellationRequested) return null;

                // 热缓存快路径：一次性读入字节后立刻释放文件句柄，走 Skia 解码 + 纯托管 BitmapSource，无 WIC/COM 隐患。
                if (key is not null &&
                    ThumbnailCache.TryGetPath(key) is { } cachedPath &&
                    TryDecodeCachedPng(cachedPath, maxEdge, maxPixels) is { } cached)
                {
                    cacheHit = true;
                    return cached;
                }

                var bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0 || bytes.Length > MaxSourceFileBytes) return null;

                var decoded = DecodeToPixels(bytes, maxWidth, maxEdge, maxPixels);
                if (decoded is null) return null;

                var (width, height, stride, pixels) = decoded.Value;
                var source = CreateFrozenBitmapSource(width, height, stride, pixels);

                // 冷解码先直接返回内存位图，再把已拷贝的托管像素异步交给低优先级单线程写盘器，消除主路径 65.9% 编码+重读开销。
                if (key is not null && ThumbnailCache.Enabled)
                    ThumbnailCacheWriter.TryEnqueue(key, width, height, stride, pixels);

                return source;
            }
            finally
            {
                DecodeGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool HasPngSignature(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        return bytes.Length >= 8 && bytes[..8].SequenceEqual(signature);
    }

    private static BitmapSource? TryDecodeCachedPng(string path, int maxEdge, long maxPixels)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 8 || info.Length > MaxCacheFileBytes)
                return null;

            var bytes = File.ReadAllBytes(path);
            if (!HasPngSignature(bytes)) return null;

            using var stream = new MemoryStream(bytes, writable: false);
            using var codec = SKCodec.Create(stream);
            if (codec is null) return null;

            var header = codec.Info;
            if (header.Width <= 0 || header.Height <= 0 ||
                header.Width > maxEdge || header.Height > maxEdge ||
                (long)header.Width * header.Height > maxPixels)
                return null;

            var decodeInfo = new SKImageInfo(header.Width, header.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var decoded = new SKBitmap(decodeInfo);
            var result = codec.GetPixels(decodeInfo, decoded.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                return null;

            var pixels = CopyPixels(decoded, out var stride);
            return CreateFrozenBitmapSource(decoded.Width, decoded.Height, stride, pixels);
        }
        catch (Exception)
        {
            return null; // 损坏缓存 → 走冷解码并异步覆盖重建
        }
    }

    public static BitmapSource? LoadBytes(
        byte[]? bytes,
        int maxWidth = 640,
        int maxEdge = DefaultMaxEdge,
        long maxPixels = DefaultMaxPixels)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length > MaxSourceFileBytes) return null;

        DecodeGate.Wait();
        try
        {
            var decoded = DecodeToPixels(bytes, maxWidth, maxEdge, maxPixels);
            if (decoded is null) return null;

            var (width, height, stride, pixels) = decoded.Value;
            return CreateFrozenBitmapSource(width, height, stride, pixels);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            DecodeGate.Release();
        }
    }

    private static (int Width, int Height, int Stride, byte[] Pixels)? DecodeToPixels(
        byte[] bytes, int maxWidth, int maxEdge, long maxPixels)
    {
        if (BurGTexture.IsBurG(bytes))
        {
            if (!BurGTexture.TryDecode(bytes, out var texture, out _, maxEdge, maxPixels) || texture is null)
                return null;

            if (maxWidth <= 0 || texture.Width <= maxWidth)
                return (texture.Width, texture.Height, texture.Width * 4, PremultiplyBgra(texture.Bgra));

            var info = new SKImageInfo(texture.Width, texture.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var burImage = SKImage.FromPixelCopy(info, texture.Bgra);
            using var burTarget = RenderBitmap(burImage, maxWidth);
            var burPixels = CopyPixels(burTarget, out var burStride);
            return (burTarget.Width, burTarget.Height, burStride, burPixels);
        }

        // SkiaSharp 分支：用 MemoryStream 替代 SKData.CreateCopy 省去原生堆拷贝；先校验头尺寸再决定是否降采样解码。
        using var stream = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return null;

        var header = codec.Info;
        if (header.Width <= 0 || header.Height <= 0 ||
            header.Width > maxEdge || header.Height > maxEdge ||
            (long)header.Width * header.Height > maxPixels)
            return null;

        var decodeWidth = header.Width;
        var decodeHeight = header.Height;
        if (maxWidth > 0 && header.Width > maxWidth)
        {
            var scaled = codec.GetScaledDimensions((float)maxWidth / header.Width);
            if (scaled.Width >= maxWidth && scaled.Width < header.Width && scaled.Height > 0)
            {
                decodeWidth = scaled.Width;
                decodeHeight = scaled.Height;
            }
        }

        var decodeInfo = new SKImageInfo(decodeWidth, decodeHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(decodeInfo);
        var result = codec.GetPixels(decodeInfo, decoded.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return null;

        if (maxWidth <= 0 || decoded.Width <= maxWidth)
        {
            var directPixels = CopyPixels(decoded, out var directStride);
            return (decoded.Width, decoded.Height, directStride, directPixels);
        }

        using var pixmap = decoded.PeekPixels();
        using var image = pixmap is not null ? SKImage.FromPixels(pixmap) : SKImage.FromBitmap(decoded);
        using var target = RenderBitmap(image, maxWidth);
        var pixels = CopyPixels(target, out var stride);
        return (target.Width, target.Height, stride, pixels);
    }

    private static SKBitmap RenderBitmap(SKImage image, int maxWidth)
    {
        var width = image.Width;
        var height = image.Height;

        if (maxWidth > 0 && width > maxWidth)
        {
            height = Math.Max(1, (int)Math.Round(height * (double)maxWidth / width));
            width = maxWidth;
        }

        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(image, new SKRect(0, 0, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        return bitmap;
    }

    private static byte[] CopyPixels(SKBitmap bitmap, out int stride)
    {
        stride = bitmap.RowBytes;
        var byteCount = checked(stride * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, byteCount);
        return pixels;
    }

    private static byte[] PremultiplyBgra(byte[] src)
    {
        var dst = new byte[src.Length];
        for (var i = 0; i + 3 < src.Length; i += 4)
        {
            var a = src[i + 3];
            if (a == 255)
            {
                dst[i] = src[i];
                dst[i + 1] = src[i + 1];
                dst[i + 2] = src[i + 2];
                dst[i + 3] = 255;
            }
            else if (a > 0)
            {
                dst[i] = (byte)((src[i] * a + 127) / 255);
                dst[i + 1] = (byte)((src[i + 1] * a + 127) / 255);
                dst[i + 2] = (byte)((src[i + 2] * a + 127) / 255);
                dst[i + 3] = a;
            }
        }
        return dst;
    }

    /// <summary>纯托管字节拷贝构造不可变 BitmapSource 并立即 Freeze，零 WIC/COM 依赖，跨线程安全。</summary>
    private static BitmapSource CreateFrozenBitmapSource(int width, int height, int stride, byte[] pixels)
    {
        var source = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Pbgra32,
            null,
            pixels,
            stride);
        source.Freeze();
        return source;
    }
}
