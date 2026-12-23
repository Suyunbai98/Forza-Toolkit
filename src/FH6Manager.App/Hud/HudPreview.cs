using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace FH6Manager.App.Hud;

internal static class HudPreview
{
    public static BitmapSource Render(HudPreset preset, double scale = 1.0, string speedUnit = "KM/H", float backdropOpacity = 0.5f)
    {
        var design = preset.DesignSize;
        var width = Math.Max(1, (int)Math.Round(design.Width * scale));
        var height = Math.Max(1, (int)Math.Round(design.Height * scale));

        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / design.Width, height / design.Height);

            var frame = new HudFrame(
                273, 8650, 0.865f, "4",
                0.82f, 0.18f, 0f, 0f,
                412f, "kW", 612f, 1.27f,
                true, speedUnit,
                false, false, false, false, true, true);

            preset.Renderer.Render(canvas, frame, backdropOpacity);
        }

        var source = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        source.WritePixels(new Int32Rect(0, 0, width, height), bitmap.GetPixels(), bitmap.RowBytes * height, bitmap.RowBytes);
        source.Freeze();
        return source;
    }
}
