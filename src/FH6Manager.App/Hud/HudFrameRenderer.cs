using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.App.Hud.Rendering;
using SkiaSharp;

namespace FH6Manager.App.Hud;

/// <summary>
/// HUD 各悬浮窗的 Skia → WriteableBitmap 绘制与位图复用。
/// 只负责“把帧画出来”，不做可见性/节流决策；具体绘制仍由 Rendering 下的 Renderer 完成。
/// </summary>
public sealed class HudFrameRenderer : IDisposable
{
    private readonly SuspensionRenderer _suspensionRenderer = new();
    private readonly TireInfoRenderer _tireRenderer = new();
    private readonly GForceRenderer _gForceRenderer = new();

    private SKBitmap? _bitmap;
    private WriteableBitmap? _writeable;
    private int _pixelWidth;
    private int _pixelHeight;

    private SKBitmap? _gBitmap;
    private WriteableBitmap? _gWriteable;
    private int _gPixelWidth;
    private int _gPixelHeight;

    private SKBitmap? _tireBitmap;
    private WriteableBitmap? _tireWriteable;
    private int _tirePixelWidth;
    private int _tirePixelHeight;

    private bool _disposed;

    private SKBitmap? _suspensionBitmap;
    private WriteableBitmap? _suspensionWriteable;
    private int _suspensionPixelWidth;
    private int _suspensionPixelHeight;

    public double RenderMain(HudWindow window, in HudFrame frame, HudPreset preset, HudPresetSettings settings)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        var dpi = VisualTreeHelper.GetDpi(window);
        var design = preset.DesignSize;
        var width = Math.Max(1, (int)Math.Round(design.Width * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(design.Height * settings.ClampedScale * dpi.DpiScaleY));

        if (_bitmap is null || _pixelWidth != width || _pixelHeight != height)
        {
            _bitmap?.Dispose();
            _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _writeable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
            _pixelWidth = width;
            _pixelHeight = height;
        }

        using (var canvas = new SKCanvas(_bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / design.Width, height / design.Height);
            preset.Renderer.Render(canvas, frame, (float)settings.BackdropOpacity);
        }

        _writeable!.WritePixels(new Int32Rect(0, 0, width, height),
            _bitmap.GetPixels(), _bitmap.RowBytes * height, _bitmap.RowBytes);

        window.SetFrame(_writeable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public double RenderGForce(GForceWindow window, in GForceFrame frame, GForceSettings settings)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        var dpi = VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)Math.Round(GForceRenderer.DesignWidth * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(GForceRenderer.DesignHeight * settings.ClampedScale * dpi.DpiScaleY));

        if (_gBitmap is null || _gPixelWidth != width || _gPixelHeight != height)
        {
            _gBitmap?.Dispose();
            _gBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _gWriteable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
            _gPixelWidth = width;
            _gPixelHeight = height;
        }

        using (var canvas = new SKCanvas(_gBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / GForceRenderer.DesignWidth, height / GForceRenderer.DesignHeight);
            _gForceRenderer.Render(canvas, frame.Lateral, frame.Longitudinal, frame.CurrentG, frame.MaxG,
                settings.Color, settings.TrailEnabled, settings.ClampedTrailSeconds, (float)settings.ClampedBackdrop);
        }

        _gWriteable!.WritePixels(new Int32Rect(0, 0, width, height),
            _gBitmap.GetPixels(), _gBitmap.RowBytes * height, _gBitmap.RowBytes);

        window.SetFrame(_gWriteable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public double RenderTire(TireWindow window, in TireFrame frame, TireSettings settings)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        var dpi = VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)Math.Round(TireInfoRenderer.DesignWidth * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(TireInfoRenderer.DesignHeight * settings.ClampedScale * dpi.DpiScaleY));

        if (_tireBitmap is null || _tirePixelWidth != width || _tirePixelHeight != height)
        {
            _tireBitmap?.Dispose();
            _tireBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _tireWriteable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
            _tirePixelWidth = width;
            _tirePixelHeight = height;
        }

        using (var canvas = new SKCanvas(_tireBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / TireInfoRenderer.DesignWidth, height / TireInfoRenderer.DesignHeight);
            _tireRenderer.Render(canvas, frame.FrontLeft, frame.FrontRight, frame.RearLeft, frame.RearRight,
                frame.SlipFrontLeft, frame.SlipFrontRight, frame.SlipRearLeft, frame.SlipRearRight,
                frame.Unit, (float)settings.ClampedBackdrop);
        }

        _tireWriteable!.WritePixels(new Int32Rect(0, 0, width, height),
            _tireBitmap.GetPixels(), _tireBitmap.RowBytes * height, _tireBitmap.RowBytes);

        window.SetFrame(_tireWriteable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public double RenderSuspension(SuspensionWindow window, in SuspensionFrame frame, SuspensionSettings settings)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        var dpi = VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)Math.Round(SuspensionRenderer.DesignWidth * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(SuspensionRenderer.DesignHeight * settings.ClampedScale * dpi.DpiScaleY));

        if (_suspensionBitmap is null || _suspensionPixelWidth != width || _suspensionPixelHeight != height)
        {
            _suspensionBitmap?.Dispose();
            _suspensionBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _suspensionWriteable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32, null);
            _suspensionPixelWidth = width;
            _suspensionPixelHeight = height;
        }

        using (var canvas = new SKCanvas(_suspensionBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / SuspensionRenderer.DesignWidth, height / SuspensionRenderer.DesignHeight);
            _suspensionRenderer.Render(canvas, frame.FrontLeft, frame.FrontRight, frame.RearLeft, frame.RearRight,
                (float)settings.ClampedBackdrop);
        }

        _suspensionWriteable!.WritePixels(new Int32Rect(0, 0, width, height),
            _suspensionBitmap.GetPixels(), _suspensionBitmap.RowBytes * height, _suspensionBitmap.RowBytes);

        window.SetFrame(_suspensionWriteable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>G 值轨迹是否仍有待淡出的点；供 TickGForce 决定静止帧是否仍需重绘。</summary>
    public bool HasActiveGForceTrail => _gForceRenderer.HasActiveGForceTrail;

    public void ResetGForceTrail() => _gForceRenderer.ResetTrail();

    public void DisposeMain()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _writeable = null;
        _pixelWidth = 0;
        _pixelHeight = 0;
    }

    public void DisposeGForce()
    {
        _gBitmap?.Dispose();
        _gBitmap = null;
        _gWriteable = null;
        _gPixelWidth = 0;
        _gPixelHeight = 0;
    }

    public void DisposeTire()
    {
        _tireBitmap?.Dispose();
        _tireBitmap = null;
        _tireWriteable = null;
        _tirePixelWidth = 0;
        _tirePixelHeight = 0;
    }

    public void DisposeSuspension()
    {
        _suspensionBitmap?.Dispose();
        _suspensionBitmap = null;
        _suspensionWriteable = null;
        _suspensionPixelWidth = 0;
        _suspensionPixelHeight = 0;
    }

    public void DisposeAll()
    {
        DisposeMain();
        DisposeGForce();
        DisposeTire();
        DisposeSuspension();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        DisposeAll();
        _gForceRenderer.Dispose();
        _tireRenderer.Dispose();
        _suspensionRenderer.Dispose();

        // 预设渲染器由静态 HudPreset.All 持有，仅在最终 Dispose（应用退出）时释放。
        foreach (var preset in HudPreset.All)
            preset.Renderer.Dispose();
    }
}
