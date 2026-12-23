using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图解码：普通 PNG/WebP 交给 SkiaSharp；burG/BCXT 纹理先解成 BGRA。
/// 解码结果按源文件内容哈希缓存到程序目录 cache/thumbs（程序目录不可写时自动禁用）。
/// </summary>
public static class ThumbnailLoader
{
    public static BitmapSource? Load(string? path, int maxWidth = 640)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            var bytes = File.ReadAllBytes(path);
            var key = ThumbnailCache.Key(bytes, maxWidth);

            if (ThumbnailCache.TryOpen(key) is { } cached)
            {
                using (cached) return ToBitmapSource(cached);
            }

            using var image = Decode(bytes);
            if (image is null) return null;

            using var target = RenderBitmap(image, maxWidth);
            ThumbnailCache.Store(key, target);
            return ToBitmapSource(target);
        }
        catch (Exception)
        {
            return null;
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

            using var bitmap = new SKBitmap(new SKImageInfo(texture.Width, texture.Height,
                SKColorType.Bgra8888, SKAlphaType.Premul));
            Marshal.Copy(texture.Bgra, 0, bitmap.GetPixels(), texture.Bgra.Length);
            return SKImage.FromBitmap(bitmap);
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
