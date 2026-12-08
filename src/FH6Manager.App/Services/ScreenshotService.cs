using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FH6Manager.App.Services;

/// <summary>把 WPF 可视元素渲染成 PNG（截图/验证用）。</summary>
public static class ScreenshotService
{
    public static void CaptureWindow(Window window, string path)
    {
        var visual = window.Content as FrameworkElement ?? window;
        Capture(visual, path);
    }

    public static void Capture(FrameworkElement visual, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(visual);
        var width = Math.Max(1, (int)(visual.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)(visual.ActualHeight * dpi.DpiScaleY));

        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(full);
        encoder.Save(stream);
    }
}
