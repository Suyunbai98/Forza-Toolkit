using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>PNG/WebP 解码（WPF 原生不支持 WebP，统一交给 SkiaSharp）。</summary>
public static class ThumbnailLoader
{
    public static BitmapSource? Load(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        try
        {
            using var data = SKData.Create(path);
            using var image = SKImage.FromEncodedData(data);
            if (image is null) return null;

            using var bitmap = new SKBitmap(new SKImageInfo(image.Width, image.Height,
                SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(bitmap))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawImage(image, 0, 0);
            }

            var writeable = new WriteableBitmap(bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Bgra32, null);
            writeable.WritePixels(new Int32Rect(0, 0, bitmap.Width, bitmap.Height),
                bitmap.GetPixels(), bitmap.RowBytes * bitmap.Height, bitmap.RowBytes);
            writeable.Freeze();
            return writeable;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
