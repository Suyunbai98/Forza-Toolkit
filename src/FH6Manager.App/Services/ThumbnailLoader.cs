using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图解码：普通 PNG/WebP 交给 SkiaSharp；burG/BCXT 纹理先解成 BGRA。
/// 缓存键由路径/大小/修改时间/maxWidth 组成；热命中用 BitmapImage 直接加载 PNG，冷解码才进 Skia。
/// </summary>
public static class ThumbnailLoader
{
    public static BitmapSource? Load(string? path, int maxWidth = 640)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            // 热缓存快路径：只读 stat 信息拼 key，命中则 BitmapImage 一步加载 PNG（不读整文件、不过 Skia）。
            var key = ThumbnailCache.Key(path, maxWidth);
            if (ThumbnailCache.TryGetPath(key) is { } cachedPath &&
                TryLoadBitmapImage(cachedPath) is { } cached)
                return cached;

            var bytes = File.ReadAllBytes(path);
            using var image = Decode(bytes);
            if (image is null) return null;

            using var target = RenderBitmap(image, maxWidth);
            ThumbnailCache.Store(key, target); // 损坏缓存自动覆盖重建
            return ToBitmapSource(target);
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

    public static BitmapSource? LoadBytes(byte[]? bytes, int maxWidth = 640)
    {
        if (bytes is null || bytes.Length == 0) return null;

        try
        {
            using var image = Decode(bytes);
            if (image is null) return null;

            using var target = RenderBitmap(image, maxWidth);
            return ToBitmapSource(target);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static SKImage? Decode(byte[] bytes)
    {
        if (BurGTexture.IsBurG(bytes))
        {
            if (!BurGTexture.TryDecode(bytes, out var texture, out _) || texture is null) return null;

            // 直接由解码后的 BGRA 内存片段生成 SKImage，绕过临时 SKBitmap + Marshal.Copy。
            var info = new SKImageInfo(texture.Width, texture.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            return SKImage.FromPixelCopy(info, texture.Bgra);
        }

        using var data = SKData.CreateCopy(bytes);
        return SKImage.FromEncodedData(data);
    }

    private static SKBitmap RenderBitmap(SKImage image, int maxWidth)
    {
        var width = image.Width;
        var height = image.Height;

        if (width > maxWidth)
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

    private static BitmapSource ToBitmapSource(SKImage image)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        image.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, 0, 0);
        return ToBitmapSource(bitmap);
    }

    private static BitmapSource ToBitmapSource(SKBitmap bitmap)
    {
        var writeable = new WriteableBitmap(bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Pbgra32, null);
        writeable.WritePixels(new Int32Rect(0, 0, bitmap.Width, bitmap.Height),
            bitmap.GetPixels(), bitmap.RowBytes * bitmap.Height, bitmap.RowBytes);
        writeable.Freeze();
        return writeable;
    }
}
