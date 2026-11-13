using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图解码：普通 PNG/WebP 交给 SkiaSharp；
/// 游戏内部的 burG/BCXT 纹理（多为 BC7）先解成 BGRA 再走同一套缩放输出。
/// </summary>
public static class ThumbnailLoader
{
    public static BitmapSource? Load(string? path, int maxWidth = 640)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            var bytes = File.ReadAllBytes(path);
            if (BurGTexture.IsBurG(bytes))
            {
                if (!BurGTexture.TryDecode(bytes, out var texture, out _) || texture is null) return null;
                return FromBgra(texture.Bgra, texture.Width, texture.Height, maxWidth);
            }

            using var data = SKData.CreateCopy(bytes);
            using var image = SKImage.FromEncodedData(data);
            return image is null ? null : Render(image, maxWidth);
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
            if (BurGTexture.IsBurG(bytes))
            {
                if (!BurGTexture.TryDecode(bytes, out var texture, out _) || texture is null) return null;
                return FromBgra(texture.Bgra, texture.Width, texture.Height, maxWidth);
            }

            using var data = SKData.CreateCopy(bytes);
            using var image = SKImage.FromEncodedData(data);
            return image is null ? null : Render(image, maxWidth);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static BitmapSource? FromBgra(byte[] bgra, int width, int height, int maxWidth)
    {
        using var source = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        Marshal.Copy(bgra, 0, source.GetPixels(), bgra.Length);
        using var image = SKImage.FromBitmap(source);
        return Render(image, maxWidth);
    }

    private static BitmapSource? Render(SKImage image, int maxWidth)
    {
        var width = image.Width;
        var height = image.Height;

        if (width > maxWidth)
        {
            height = Math.Max(1, (int)Math.Round(height * (double)maxWidth / width));
            width = maxWidth;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(image, new SKRect(0, 0, width, height),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        var writeable = new WriteableBitmap(bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Bgra32, null);
        writeable.WritePixels(new Int32Rect(0, 0, bitmap.Width, bitmap.Height),
            bitmap.GetPixels(), bitmap.RowBytes * bitmap.Height, bitmap.RowBytes);
        writeable.Freeze();
        return writeable;
    }
}
