using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图解码：普通 PNG/WebP 交给 SkiaSharp（先 SKCodec 头校验再解像素）；burG/BCXT 纹理先解成 BGRA。
/// 四层防线：32 MB 文件体积上限、单边 4096 / 16 MP 像素上限（大图 8192 / 33 MP）、全局 2~3 路冷解码信号量、
/// 纯托管 BitmapSource.Create / 缓存 PNG 统一加载（彻底消除后台线程 WriteableBitmap 非托管资源争抢）。
/// </summary>
public static class ThumbnailLoader
{
    /// <summary>单张源文件体积上限（32 MB），读取前即按 FileInfo.Length 拒绝。</summary>
    public const long MaxSourceFileBytes = 32L * 1024 * 1024;

    /// <summary>缩略图默认单边与总像素上限（4096 / 16 MP，BGRA 约 64 MB）。</summary>
    public const int DefaultMaxEdge = 4096;
    public const long DefaultMaxPixels = 16_777_216;

    /// <summary>大图查看器放宽的单边与总像素上限（8192 / 33 MP）。</summary>
    public const int ViewerMaxEdge = 8192;
    public const long ViewerMaxPixels = 33_554_432;

    /// <summary>全局共享冷解码并发上限（2~3 路）；热缓存快路径不占用此信号量。</summary>
    private static readonly SemaphoreSlim ColdDecodeGate =
        new(Math.Clamp(Environment.ProcessorCount / 2, 2, 3));

    public static BitmapSource? Load(
        string? path,
        int maxWidth = 640,
        int maxEdge = DefaultMaxEdge,
        long maxPixels = DefaultMaxPixels,
        bool useCache = true,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path) || cancellationToken.IsCancellationRequested) return null;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxSourceFileBytes)
                return null;

            // 热缓存快路径：只读 stat 信息拼 key，命中则 BitmapImage 一步加载 PNG（不排队、不读整文件、不过 Skia）。
            string? key = null;
            if (useCache)
            {
                key = ThumbnailCache.Key(path, maxWidth);
                if (ThumbnailCache.TryGetPath(key) is { } cachedPath &&
                    TryLoadBitmapImage(cachedPath) is { } cached)
                    return cached;
            }

            // 冷解码路径：全局信号量统一限流，防止首次冷启动瞬时非托管内存/句柄峰值。
            ColdDecodeGate.Wait(cancellationToken);
            try
            {
                if (cancellationToken.IsCancellationRequested) return null;

                // 排队期间可能已由并发请求落盘缓存，直接命中快路径。
                if (key is not null &&
                    ThumbnailCache.TryGetPath(key) is { } racedPath &&
                    TryLoadBitmapImage(racedPath) is { } raced)
                    return raced;

                var bytes = File.ReadAllBytes(path);
                if (bytes.Length == 0 || bytes.Length > MaxSourceFileBytes) return null;

                using var image = Decode(bytes, maxEdge, maxPixels);
                if (image is null) return null;

                using var target = RenderBitmap(image, maxWidth);
                if (key is not null &&
                    ThumbnailCache.Store(key, target) is { } storedPath &&
                    TryLoadBitmapImage(storedPath) is { } fromCache)
                    return fromCache;

                return ToBitmapSource(target);
            }
            finally
            {
                ColdDecodeGate.Release();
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

    private static bool HasPngSignature(string path)
    {
        try
        {
            ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            Span<byte> actual = stackalloc byte[8];
            using var stream = File.OpenRead(path);
            return stream.Read(actual) == 8 && actual.SequenceEqual(signature);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static BitmapSource? TryLoadBitmapImage(string path)
    {
        try
        {
            // BitmapImage 对部分损坏内容可能延迟报错，先校验 PNG 签名确保降级路径可靠。
            if (!HasPngSignature(path)) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // 损坏缓存 → 走冷解码并覆盖重建
        }
    }

    public static BitmapSource? LoadBytes(
        byte[]? bytes,
        int maxWidth = 640,
        int maxEdge = DefaultMaxEdge,
        long maxPixels = DefaultMaxPixels)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length > MaxSourceFileBytes) return null;

        ColdDecodeGate.Wait();
        try
        {
            using var image = Decode(bytes, maxEdge, maxPixels);
            if (image is null) return null;

            using var target = RenderBitmap(image, maxWidth);
            return ToBitmapSource(target);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ColdDecodeGate.Release();
        }
    }

    private static SKImage? Decode(byte[] bytes, int maxEdge, long maxPixels)
    {
        if (BurGTexture.IsBurG(bytes))
        {
            if (!BurGTexture.TryDecode(bytes, out var texture, out _, maxEdge, maxPixels) || texture is null)
                return null;

            // 直接由解码后的 BGRA 内存片段生成 SKImage，绕过临时 SKBitmap + Marshal.Copy。
            var info = new SKImageInfo(texture.Width, texture.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            return SKImage.FromPixelCopy(info, texture.Bgra);
        }

        // SkiaSharp 分支：先用 SKCodec.Create 仅解析头尺寸，超限直接拒绝，不分配像素缓冲区。
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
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

        return SKImage.FromBitmap(decoded);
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

    /// <summary>纯托管字节拷贝构造不可变 BitmapSource 并立即 Freeze，避免后台线程构造 WriteableBitmap 争抢非托管 MIL 资源。</summary>
    private static BitmapSource ToBitmapSource(SKBitmap bitmap)
    {
        var stride = bitmap.RowBytes;
        var byteCount = checked(stride * bitmap.Height);
        var pixels = new byte[byteCount];
        Marshal.Copy(bitmap.GetPixels(), pixels, 0, byteCount);

        var source = BitmapSource.Create(
            bitmap.Width,
            bitmap.Height,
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
