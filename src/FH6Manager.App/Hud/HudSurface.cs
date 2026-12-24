using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;

namespace FH6Manager.App.Hud;

/// <summary>
/// WriteableBitmap.BackBuffer 与 Skia SKSurface 的零拷贝直绘封装：
/// 锁定 BackBuffer 后直接在其物理内存上创建 SKSurface，省去中间 SKBitmap 与每帧 WritePixels 整图拷贝。
/// 仅在 WPF UI 调度线程调用；SKSurface 必须在 Unlock 前释放（using 保证）。
/// </summary>
internal sealed class HudSurface : IDisposable
{
    private WriteableBitmap? _bitmap;
    private int _width;
    private int _height;

    public WriteableBitmap Render<TState>(
        Visual target,
        float designWidth,
        float designHeight,
        double scale,
        in TState state,
        Action<SKCanvas, TState> draw)
    {
        var dpi = VisualTreeHelper.GetDpi(target);
        var w = Math.Max(1, (int)Math.Round(designWidth * scale * dpi.DpiScaleX));
        var h = Math.Max(1, (int)Math.Round(designHeight * scale * dpi.DpiScaleY));

        if (_bitmap is null || _width != w || _height != h)
        {
            _width = w;
            _height = h;
            _bitmap = new WriteableBitmap(w, h, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
        }

        _bitmap.Lock();
        try
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, _bitmap.BackBuffer, _bitmap.BackBufferStride);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(w / designWidth, h / designHeight);
            draw(canvas, state);
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
        }
        finally
        {
            _bitmap.Unlock();
        }

        return _bitmap;
    }

    public void Dispose()
    {
        _bitmap = null;
        _width = 0;
        _height = 0;
    }
}
