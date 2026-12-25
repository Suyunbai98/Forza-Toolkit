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

    /// <summary>
    /// 像素快照回调：在 BackBuffer 仍处于 Lock 状态时调用（ptr,width,height,stride），
    /// 供 OBS 推送器立即拷入复用双缓冲；无人订阅时回调内部快速返回。空目标（离屏 OBS）不触发。
    /// </summary>
    public Action<IntPtr, int, int, int>? PixelsRendered { get; set; }

    /// <summary>target 为 null 时按 1.0 DPI 离屏绘制（用于仅 OBS 在线、桌面 HUD 窗口已关闭）。</summary>
    public WriteableBitmap Render<TState>(
        Visual? target,
        float designWidth,
        float designHeight,
        double scale,
        in TState state,
        Action<SKCanvas, TState> draw)
    {
        double dpiScaleX, dpiScaleY;
        if (target is not null)
        {
            var dpi = VisualTreeHelper.GetDpi(target);
            dpiScaleX = dpi.DpiScaleX;
            dpiScaleY = dpi.DpiScaleY;
        }
        else
        {
            dpiScaleX = 1.0;
            dpiScaleY = 1.0;
        }

        var w = Math.Max(1, (int)Math.Round(designWidth * scale * dpiScaleX));
        var h = Math.Max(1, (int)Math.Round(designHeight * scale * dpiScaleY));

        if (_bitmap is null || _width != w || _height != h)
        {
            _width = w;
            _height = h;
            _bitmap = new WriteableBitmap(w, h, 96 * dpiScaleX, 96 * dpiScaleY, PixelFormats.Pbgra32, null);
        }

        _bitmap.Lock();
        try
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, _bitmap.BackBuffer, _bitmap.BackBufferStride);
            if (surface is null) return _bitmap;
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(w / designWidth, h / designHeight);
            draw(canvas, state);
            _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));

            // OBS 推送：必须在 Unlock 之前把 BackBuffer 像素拷入托管缓冲。
            PixelsRendered?.Invoke(_bitmap.BackBuffer, w, h, _bitmap.BackBufferStride);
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
