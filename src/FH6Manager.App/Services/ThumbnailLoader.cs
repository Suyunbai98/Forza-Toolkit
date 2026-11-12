using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>PNG/WebP 解码（WPF 原生不支持 WebP，统一交给 SkiaSharp），并按最大宽度缩放。</summary>
public static class ThumbnailLoader
{
    public static BitmapSource? Load(string? path, int maxWidth = 640)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            using var data = SKData.Create(path);
            return Decode(data, maxWidth);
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
            using var data = SKData.CreateCopy(bytes);
            return Decode(data, maxWidth);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static BitmapSource? Decode(SKData data, int maxWidth)
    {
        using var image = SKImage.FromEncodedData(data);
        if (image is null) return null;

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
