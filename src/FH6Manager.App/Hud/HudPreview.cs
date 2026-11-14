using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.App.Hud.Rendering;
using SkiaSharp;

namespace FH6Manager.App.Hud;

internal static class HudPreview
{
    public static BitmapSource Render(double scale = 1.0, string unitLabel = "KM/H")
    {
        var width = Math.Max(1, (int)Math.Round(450 * scale));
        var height = Math.Max(1, (int)Math.Round(140 * scale));

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / 450f, height / 140f);

            var frame = new HudFrame(273, 8650, 0.865f, "4", 0.82f, 0.18f,
                true, unitLabel, false, false, false, false);
            new RacingStripRenderer().Render(canvas, frame);
        }

        var source = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        source.WritePixels(new Int32Rect(0, 0, width, height), bitmap.GetPixels(), bitmap.RowBytes * height, bitmap.RowBytes);
        source.Freeze();
        return source;
    }
}
