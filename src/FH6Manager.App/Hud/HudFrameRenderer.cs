using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.App.Hud.Obs;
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

    private readonly HudSurface _mainSurface = new();
    private readonly HudSurface _gForceSurface = new();
    private readonly HudSurface _tireSurface = new();
    private readonly HudSurface _suspensionSurface = new();

    private ObsFramePusher? _obsMainPusher;
    private ObsFramePusher? _obsGForcePusher;
    private ObsFramePusher? _obsTirePusher;
    private ObsFramePusher? _obsSuspensionPusher;

    private bool _disposed;

    public HudFrameRenderer()
    {
        _mainSurface.PixelsRendered = OnMainPixels;
        _gForceSurface.PixelsRendered = OnGForcePixels;
        _tireSurface.PixelsRendered = OnTirePixels;
        _suspensionSurface.PixelsRendered = OnSuspensionPixels;
    }

    /// <summary>绑定/解绑 OBS 帧推送器；null 表示该频道不推流。</summary>
    internal void SetObsPushers(ObsFramePusher? main, ObsFramePusher? gforce, ObsFramePusher? tire, ObsFramePusher? suspension)
    {
        _obsMainPusher = main;
        _obsGForcePusher = gforce;
        _obsTirePusher = tire;
        _obsSuspensionPusher = suspension;
    }

    private void OnMainPixels(IntPtr pixels, int width, int height, int rowBytes) =>
        _obsMainPusher?.TrySubmit(pixels, width, height, rowBytes);

    private void OnGForcePixels(IntPtr pixels, int width, int height, int rowBytes) =>
        _obsGForcePusher?.TrySubmit(pixels, width, height, rowBytes);

    private void OnTirePixels(IntPtr pixels, int width, int height, int rowBytes) =>
        _obsTirePusher?.TrySubmit(pixels, width, height, rowBytes);

    private void OnSuspensionPixels(IntPtr pixels, int width, int height, int rowBytes) =>
        _obsSuspensionPusher?.TrySubmit(pixels, width, height, rowBytes);

    public double RenderMain(HudWindow? window, in HudFrame frame, HudPreset preset, HudPresetSettings settings,
        double minRenderScale = 0)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var localFrame = frame;
        var backdrop = (float)settings.BackdropOpacity;
        var design = preset.DesignSize;

        var state = (Frame: localFrame, Preset: preset, Backdrop: backdrop);
        var writeable = _mainSurface.Render(window, design.Width, design.Height, settings.ClampedScale, in state,
            static (canvas, s) => s.Preset.Renderer.Render(canvas, s.Frame, s.Backdrop), minRenderScale);
        window?.SetFrame(writeable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public double RenderGForce(GForceWindow? window, in GForceFrame frame, GForceSettings settings,
        double minRenderScale = 0)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var localFrame = frame;
        var color = settings.Color;
        var trailEnabled = settings.TrailEnabled;
        var trailSeconds = settings.ClampedTrailSeconds;
        var backdrop = (float)settings.ClampedBackdrop;

        var state = (Renderer: _gForceRenderer, Frame: localFrame, Color: color,
            TrailEnabled: trailEnabled, TrailSeconds: trailSeconds, Backdrop: backdrop);
        var writeable = _gForceSurface.Render(window, GForceRenderer.DesignWidth, GForceRenderer.DesignHeight,
            settings.ClampedScale, in state,
            static (canvas, s) => s.Renderer.Render(canvas, s.Frame.Lateral, s.Frame.Longitudinal,
                s.Frame.CurrentG, s.Frame.MaxG, s.Color, s.TrailEnabled, s.TrailSeconds, s.Backdrop),
            minRenderScale);
        window?.SetFrame(writeable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public double RenderTire(TireWindow? window, in TireFrame frame, TireSettings settings,
        double minRenderScale = 0)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var localFrame = frame;
        var backdrop = (float)settings.ClampedBackdrop;

        var state = (Renderer: _tireRenderer, Frame: localFrame, Backdrop: backdrop);
        var writeable = _tireSurface.Render(window, TireInfoRenderer.DesignWidth, TireInfoRenderer.DesignHeight,
            settings.ClampedScale, in state,
            static (canvas, s) => s.Renderer.Render(canvas, s.Frame.FrontLeft, s.Frame.FrontRight,
                s.Frame.RearLeft, s.Frame.RearRight,
                s.Frame.SlipFrontLeft, s.Frame.SlipFrontRight, s.Frame.SlipRearLeft, s.Frame.SlipRearRight,
                s.Frame.Unit, s.Backdrop),
            minRenderScale);
        window?.SetFrame(writeable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    public double RenderSuspension(SuspensionWindow? window, in SuspensionFrame frame, SuspensionSettings settings,
        double minRenderScale = 0)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var localFrame = frame;
        var backdrop = (float)settings.ClampedBackdrop;

        var state = (Renderer: _suspensionRenderer, Frame: localFrame, Backdrop: backdrop);
        var writeable = _suspensionSurface.Render(window, SuspensionRenderer.DesignWidth, SuspensionRenderer.DesignHeight,
            settings.ClampedScale, in state,
            static (canvas, s) => s.Renderer.Render(canvas, s.Frame.FrontLeft, s.Frame.FrontRight,
                s.Frame.RearLeft, s.Frame.RearRight, s.Backdrop),
            minRenderScale);
        window?.SetFrame(writeable);

        return System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    /// <summary>G 值轨迹是否仍有待淡出的点；供 TickGForce 决定静止帧是否仍需重绘。</summary>
    public bool HasActiveGForceTrail => _gForceRenderer.HasActiveGForceTrail;

    public void ResetGForceTrail() => _gForceRenderer.ResetTrail();

    public void DisposeMain() => _mainSurface.Dispose();

    public void DisposeGForce() => _gForceSurface.Dispose();

    public void DisposeTire() => _tireSurface.Dispose();

    public void DisposeSuspension() => _suspensionSurface.Dispose();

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
        // 预设渲染器是进程级公共资源，由 HudPreset.DisposeAll() 在 App.OnExit 统一释放；
        // 这里不释放，避免局部销毁/单元测试误伤全局预设。
    }
}
