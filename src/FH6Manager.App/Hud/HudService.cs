using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FH6Manager.App.Hud.Rendering;
using FH6Manager.App.Services;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Save;
using FH6Manager.Core.Telemetry;
using SkiaSharp;

namespace FH6Manager.App.Hud;

/// <summary>HUD 生命周期、渲染循环与窗口交互。</summary>
public sealed class HudService
{
    private const float DesignWidth = 450f;
    private const float DesignHeight = 140f;

    public static HudService Instance { get; } = new();


    private TelemetryListener? _listener;
    private HudWindow? _window;
    private DispatcherTimer? _topmostTimer;

    private SKBitmap? _bitmap;
    private WriteableBitmap? _writeable;
    private int _pixelWidth;
    private int _pixelHeight;

    private HudFrame _lastFrame;
    private bool _hasFrame;

    private SuspensionWindow? _suspensionWindow;
    private SKBitmap? _suspensionBitmap;
    private WriteableBitmap? _suspensionWriteable;
    private int _suspensionPixelWidth;
    private int _suspensionPixelHeight;
    private readonly SuspensionRenderer _suspensionRenderer = new();
    private SuspensionFrame _suspensionLastFrame;
    private bool _suspensionHasFrame;

    private TireWindow? _tireWindow;
    private SKBitmap? _tireBitmap;
    private WriteableBitmap? _tireWriteable;
    private int _tirePixelWidth;
    private int _tirePixelHeight;
    private readonly TireInfoRenderer _tireRenderer = new();
    private TireFrame _tireLastFrame;
    private bool _tireHasFrame;

    private GForceWindow? _gWindow;
    private SKBitmap? _gBitmap;
    private WriteableBitmap? _gWriteable;
    private int _gPixelWidth;
    private int _gPixelHeight;
    private readonly GForceRenderer _gRenderer = new();
    private GForceFrame _gLastFrame;
    private bool _gHasFrame;
    private float _gLat;
    private float _gLon;
    private float _gPeak;
    private bool _loopAttached;
    private float _smoothedRpm;
    private float _smoothedThrottle;
    private float _smoothedBrake;
    private string _gear = "N";
    private bool _blink;
    private DateTime _lastBlinkAt;
    private readonly DrsEvaluator _drs = new();
    private CarCatalog? _catalog;
    private int _lastCarId;
    private long _lastTickTimestamp;
    private long _lastFrameTimestamp;
    private int _frameIntervalMs = 16;
    private DrsState _drsState;

    public event Action? StateChanged;

    public HudSettings Settings => SettingsStore.Current.Hud;

    public HudPreset Preset => HudPreset.Get(Settings.PresetId);

    public TelemetryHub? Hub => _listener?.Hub;

    public HudWindow? Window => _window;

    public bool IsRunning => _window is not null;

    public bool IsPreviewMode { get; private set; }

    private bool _previewWasRunning;

    public bool IsGForceRunning => _gWindow is not null;

    public bool IsTireRunning => _tireWindow is not null;

    public bool IsSuspensionRunning => _suspensionWindow is not null;

    public SuspensionWindow? SuspensionWindow => _suspensionWindow;

    public TireWindow? TireWindow => _tireWindow;

    public bool IsAnyRunning => IsRunning || IsGForceRunning || IsTireRunning || IsSuspensionRunning;

    public GForceWindow? GForceWindow => _gWindow;

    public string? LastError { get; private set; }

    public double LastRenderMs { get; private set; }

    public void AutoStart()
    {
        if (Settings.Enabled) Start();
    }

    public bool Start()
    {
        if (IsRunning) return false;

        SettingsStore.Load();
        LastError = null;

        if (!EnsureListener()) return false;

        var window = new HudWindow(Settings);
        window.ToggleHotkeyPressed += OnToggleHotkey;
        window.EditHotkeyPressed += OnEditHotkey;
        window.PositionChanged += SavePosition;
        window.EditStateChanged += OnMainEditStateChanged;
        window.GForceResetHotkeyPressed += ResetGForcePeak;

        _window = window;
        window.Show();
        window.EnsureTopmost();

        EnsureLoop();
        if (Settings.GForce.Enabled) ShowGForceWindow();
        if (Settings.Tire.Enabled) ShowTireWindow();
        if (Settings.Suspension.Enabled) ShowSuspensionWindow();

        StateChanged?.Invoke();
        return true;
    }

    public void Stop()
    {
        IsPreviewMode = false;

        if (_window is not null)
        {
            _window.PositionChanged -= SavePosition;
            _window.EditStateChanged -= OnMainEditStateChanged;
            _window.GForceResetHotkeyPressed -= ResetGForcePeak;
            _window.Close();
            _window = null;
        }

        CloseGForceWindow();
        CloseTireWindow();
        CloseSuspensionWindow();

        _bitmap?.Dispose();
        _bitmap = null;
        _writeable = null;
        _pixelWidth = 0;
        _pixelHeight = 0;
        _hasFrame = false;

        StopInfrastructureIfIdle();
        StateChanged?.Invoke();
    }

    public void SetGForceEnabled(bool enabled)
    {
        Settings.GForce.Enabled = enabled;
        SettingsStore.Save();

        if (IsRunning)
        {
            if (enabled) ShowGForceWindow();
            else CloseGForceWindow();
        }

        StateChanged?.Invoke();
    }

    public void SetSuspensionEnabled(bool enabled)
    {
        Settings.Suspension.Enabled = enabled;
        SettingsStore.Save();

        if (IsRunning)
        {
            if (enabled) ShowSuspensionWindow();
            else CloseSuspensionWindow();
        }

        StateChanged?.Invoke();
    }

    private void ShowSuspensionWindow()
    {
        if (_suspensionWindow is not null || !IsRunning) return;

        var window = new SuspensionWindow(Settings.Suspension);
        window.PositionChanged += SaveSuspensionPosition;

        _suspensionWindow = window;
        _suspensionHasFrame = false;
        window.Show();
        window.EnsureTopmost();
        StateChanged?.Invoke();
    }

    private void CloseSuspensionWindow()
    {
        if (_suspensionWindow is null) return;

        _suspensionWindow.PositionChanged -= SaveSuspensionPosition;
        _suspensionWindow.Close();
        _suspensionWindow = null;

        _suspensionBitmap?.Dispose();
        _suspensionBitmap = null;
        _suspensionWriteable = null;
        _suspensionPixelWidth = 0;
        _suspensionPixelHeight = 0;
        _suspensionHasFrame = false;
        StateChanged?.Invoke();
    }

    public void SaveSuspensionPosition()
    {
        if (_suspensionWindow is null) return;

        Settings.Suspension.X = _suspensionWindow.Left;
        Settings.Suspension.Y = _suspensionWindow.Top;
        SettingsStore.Save();
    }

    public void ResetSuspensionPosition()
    {
        _suspensionWindow?.ResetPosition();
        SaveSuspensionPosition();
    }

    public void SetTireEnabled(bool enabled)
    {
        Settings.Tire.Enabled = enabled;
        SettingsStore.Save();

        if (IsRunning)
        {
            if (enabled) ShowTireWindow();
            else CloseTireWindow();
        }

        StateChanged?.Invoke();
    }

    private void ShowTireWindow()
    {
        if (_tireWindow is not null || !IsRunning) return;

        var window = new TireWindow(Settings.Tire);
        window.PositionChanged += SaveTirePosition;

        _tireWindow = window;
        _tireHasFrame = false;
        window.Show();
        window.EnsureTopmost();
        StateChanged?.Invoke();
    }

    private void CloseTireWindow()
    {
        if (_tireWindow is null) return;

        _tireWindow.PositionChanged -= SaveTirePosition;
        _tireWindow.Close();
        _tireWindow = null;

        _tireBitmap?.Dispose();
        _tireBitmap = null;
        _tireWriteable = null;
        _tirePixelWidth = 0;
        _tirePixelHeight = 0;
        _tireHasFrame = false;
        StateChanged?.Invoke();
    }

    public void SaveTirePosition()
    {
        if (_tireWindow is null) return;

        Settings.Tire.X = _tireWindow.Left;
        Settings.Tire.Y = _tireWindow.Top;
        SettingsStore.Save();
    }

    public void ResetTirePosition()
    {
        _tireWindow?.ResetPosition();
        SaveTirePosition();
    }

    public void ResetGForcePeak()
    {
        _gPeak = 0;
        _gHasFrame = false;
    }

    private void ShowGForceWindow()
    {
        if (_gWindow is not null || !IsRunning) return;

        var window = new GForceWindow(Settings.GForce);
        window.PositionChanged += SaveGForcePosition;

        _gWindow = window;
        _gHasFrame = false;
        _gPeak = 0;
        _gRenderer.ResetTrail();
        window.Show();
        window.EnsureTopmost();
        StateChanged?.Invoke();
    }

    private void CloseGForceWindow()
    {
        if (_gWindow is null) return;

        _gWindow.PositionChanged -= SaveGForcePosition;
        _gWindow.Close();
        _gWindow = null;

        _gBitmap?.Dispose();
        _gBitmap = null;
        _gWriteable = null;
        _gPixelWidth = 0;
        _gPixelHeight = 0;
        _gHasFrame = false;
        StateChanged?.Invoke();
    }

    public bool TogglePreview()
    {
        if (IsPreviewMode)
        {
            ExitPreview();
            return true;
        }

        _previewWasRunning = IsRunning;

        if (!IsRunning && !Start()) return false;

        IsPreviewMode = true;
        StateChanged?.Invoke();
        return true;
    }

    public void ExitPreview()
    {
        if (!IsPreviewMode) return;

        IsPreviewMode = false;

        if (!_previewWasRunning) Stop();

        StateChanged?.Invoke();
    }

    public void ApplySettings()
    {
        if (!IsAnyRunning) return;

        var addressChanged = _listener is not null &&
                             (!_listener.Address.Equals(ParseAddress()) || _listener.Port != Settings.Port);

        if (addressChanged)
        {
            _listener!.Dispose();
            try
            {
                _listener = CreateListener();
                LastError = null;
            }
            catch (Exception ex)
            {
                _listener = null;
                LastError = "无法监听 " + Settings.ListenAddress + ":" + Settings.Port + "：" + ex.Message;
            }
        }

        _frameIntervalMs = (int)Math.Round(1000.0 / Settings.ClampedFps);

        _window?.ApplySettings();
        _window?.RebindHotkeys();
        _window?.EnsureTopmost();

        if (IsRunning)
        {
            if (Settings.GForce.Enabled && _gWindow is null) ShowGForceWindow();
            else if (!Settings.GForce.Enabled && _gWindow is not null) CloseGForceWindow();

            if (Settings.Tire.Enabled && _tireWindow is null) ShowTireWindow();
            else if (!Settings.Tire.Enabled && _tireWindow is not null) CloseTireWindow();

            if (Settings.Suspension.Enabled && _suspensionWindow is null) ShowSuspensionWindow();
            else if (!Settings.Suspension.Enabled && _suspensionWindow is not null) CloseSuspensionWindow();
        }

        _gWindow?.ApplySettings();
        _gWindow?.EnsureTopmost();
        _tireWindow?.ApplySettings();
        _tireWindow?.EnsureTopmost();
        _suspensionWindow?.ApplySettings();
        _suspensionWindow?.EnsureTopmost();
        _gRenderer.ResetTrail();
        InvalidateFrames();
        StateChanged?.Invoke();
    }

    public void InvalidateFrames()
    {
        _hasFrame = false;
        _gHasFrame = false;
        _tireHasFrame = false;
        _suspensionHasFrame = false;
    }

    public void SetPreset(string presetId)
    {
        if (string.Equals(Settings.PresetId, presetId, StringComparison.OrdinalIgnoreCase)) return;

        Settings.PresetId = presetId;
        SettingsStore.Save();
        ApplySettings();
        _window?.ApplyPresetPosition();
        InvalidateFrames();
        StateChanged?.Invoke();
    }

    public void ResetPosition()
    {
        _window?.ResetPosition();
        SavePosition();
    }

    public void SavePosition()
    {
        if (_window is null) return;

        Settings.Current.X = _window.Left;
        Settings.Current.Y = _window.Top;
        SettingsStore.Save();
    }

    public void ToggleGForceEditing()
    {
        _gWindow?.SetEditing(!_gWindow.IsEditing);
    }

    public void ResetGForcePosition()
    {
        _gWindow?.ResetPosition();
        SaveGForcePosition();
    }

    public void SaveGForcePosition()
    {
        if (_gWindow is null) return;

        Settings.GForce.X = _gWindow.Left;
        Settings.GForce.Y = _gWindow.Top;
        SettingsStore.Save();
    }

    private bool EnsureListener()
    {
        if (_listener is not null) return true;

        try
        {
            _listener = CreateListener();
            _catalog = TryLoadCatalog();
            _drs.Reset();
            _lastCarId = 0;
            return true;
        }
        catch (Exception ex)
        {
            _listener = null;
            LastError = "无法监听 " + Settings.ListenAddress + ":" + Settings.Port + "：" + ex.Message;
            return false;
        }
    }

    private void EnsureLoop()
    {
        if (_loopAttached) return;

        _frameIntervalMs = (int)Math.Round(1000.0 / Settings.ClampedFps);
        _lastFrameTimestamp = 0;
        CompositionTarget.Rendering += OnCompositionRendering;

        _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _topmostTimer.Tick += (_, _) =>
        {
            _window?.EnsureTopmost();
            _gWindow?.EnsureTopmost();
        };
        _topmostTimer.Start();
        _loopAttached = true;
    }

    private void StopInfrastructureIfIdle()
    {
        if (IsAnyRunning) return;

        if (_loopAttached)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _loopAttached = false;
        }

        _topmostTimer?.Stop();
        _topmostTimer = null;

        _listener?.Dispose();
        _listener = null;
    }

    private static CarCatalog? TryLoadCatalog()
    {
        try
        {
            return CarCatalog.LoadDefault(GameTitle.FH6);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private TelemetryListener CreateListener()
    {
        var listener = new TelemetryListener(ParseAddress(), Settings.Port);
        listener.Start();
        return listener;
    }

    private IPAddress ParseAddress()
    {
        var text = Settings.ListenAddress?.Trim();
        return string.IsNullOrEmpty(text) || !IPAddress.TryParse(text, out var address)
            ? IPAddress.Loopback
            : address;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastFrameTimestamp != 0)
        {
            var gapMs = System.Diagnostics.Stopwatch.GetElapsedTime(_lastFrameTimestamp, now).TotalMilliseconds;
            if (gapMs < _frameIntervalMs) return;
        }

        _lastFrameTimestamp = now;
        Tick();
        TickGForce();
        TickTire();
        TickSuspension();
    }

    private void OnToggleHotkey()
    {
        if (_window is null) return;

        if (_window.IsVisible) _window.Hide();
        else
        {
            _window.Show();
            _window.EnsureTopmost();
        }
    }

    private void OnEditHotkey()
    {
        if (_window is not null) _window.SetEditing(!_window.IsEditing);
    }

    private void OnMainEditStateChanged(bool editing)
    {
        _gWindow?.SetEditing(editing);
        _tireWindow?.SetEditing(editing);
        _suspensionWindow?.SetEditing(editing);
    }

    private void Tick()
    {
        if (_window is null || _listener is null || !_window.IsVisible) return;

        var hasData = _listener.Hub.TryGetSnapshot(out var packet, out var age);

        var stale = !hasData || age > TimeSpan.FromSeconds(1);
        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (_window.Opacity > 0) _window.Opacity = 0;
            return;
        }

        if (_window.Opacity <= 0) _window.Opacity = Settings.Current.ClampedOpacity;

        var maxRpm = hasData && packet.EngineMaxRpm > 1 ? packet.EngineMaxRpm : 10000f;
        var targetRpm = hasData ? Math.Clamp(packet.CurrentEngineRpm / maxRpm, 0f, 1f) : 0f;
        var targetThrottle = hasData ? packet.Throttle / 255f : 0f;
        var targetBrake = hasData ? packet.Brake / 255f : 0f;

        // 油门/刹车保留轻量平滑（视觉更稳），转速快速跟随
        _smoothedThrottle = Smooth(_smoothedThrottle, targetThrottle, Settings.ClampedThrottleEma);
        _smoothedBrake = Smooth(_smoothedBrake, targetBrake, Settings.ClampedThrottleEma);
        _smoothedRpm = Smooth(_smoothedRpm, targetRpm, Settings.ClampedRpmEma);

        if (hasData)
        {
            if (packet.Gear == 11)
            {
                // 换挡中：保持上一挡
            }
            else if (packet.Gear == 0)
            {
                _gear = "N";
            }
            else
            {
                _gear = packet.Gear.ToString();
            }
        }

        var nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        var delta = _lastTickTimestamp == 0
            ? TimeSpan.Zero
            : System.Diagnostics.Stopwatch.GetElapsedTime(_lastTickTimestamp, nowTs);
        _lastTickTimestamp = nowTs;
        if (delta > TimeSpan.FromMilliseconds(250)) delta = TimeSpan.FromMilliseconds(250);

        if (hasData && racing)
        {
            if (packet.CarOrdinal != _lastCarId)
            {
                _lastCarId = packet.CarOrdinal;
                _drs.Reset();
            }

            var entry = DrsCars.All.FirstOrDefault(c => c.CarId == packet.CarOrdinal);
            var catalogName = _catalog is not null && _catalog.TryGet(packet.CarOrdinal, out var info)
                ? info.Name
                : null;

            _drsState = _drs.Update(entry, catalogName, packet.Speed * 3.6f,
                packet.Brake / 255f, delta);
        }
        else
        {
            _drs.Reset();
            _drsState = default;
        }

        var mph = Settings.Units.Equals("mph", StringComparison.OrdinalIgnoreCase);
        var speed = hasData ? packet.Speed * (mph ? 2.2369363f : 3.6f) : 0f;

        var powerKw = hasData ? Math.Max(0f, packet.Power / 1000f) : 0f;
        var (powerValue, powerUnit) = Settings.PowerUnit.ToUpperInvariant() switch
        {
            "PS" => (powerKw * 1.35962f, "PS"),
            "HP" => (powerKw * 1.34102f, "HP"),
            _ => (powerKw, "kW"),
        };

        var torque = hasData ? Math.Max(0f, packet.Torque) : 0f;
        var boostBar = hasData ? Math.Max(0f, packet.Boost * 0.0689476f) : 0f;
        var clutch = hasData ? packet.Clutch / 255f : 0f;
        var handbrake = hasData ? packet.Handbrake / 255f : 0f;

        var redline = _smoothedRpm >= 0.95f;
        var now = DateTime.UtcNow;
        if (now - _lastBlinkAt > TimeSpan.FromMilliseconds(250))
        {
            _blink = !_blink;
            _lastBlinkAt = now;
        }

        var frame = new HudFrame(
            MathF.Round(speed),
            hasData ? (int)MathF.Round(packet.CurrentEngineRpm) : 0,
            _smoothedRpm,
            _gear,
            _smoothedThrottle,
            _smoothedBrake,
            clutch,
            handbrake,
            powerValue,
            powerUnit,
            torque,
            boostBar,
            racing,
            mph ? "MPH" : "KM/H",
            redline,
            hasData && packet.Gear == 11,
            stale,
            redline && _blink,
            _drsState.Supported,
            _drsState.Active);

        if (_hasFrame && frame.Equals(_lastFrame)) return;

        _lastFrame = frame;
        _hasFrame = true;
        Render(frame);
    }

    private static float Smooth(float current, float target, double alpha)
    {
        if (alpha <= 0) return target;
        return current + (target - current) * (float)Math.Clamp(alpha, 0.0, 1.0);
    }

    private void TickGForce()
    {
        if (_gWindow is null || _listener is null || !_gWindow.IsVisible) return;

        var hasData = _listener.Hub.TryGetSnapshot(out var packet, out var age);
        var stale = !hasData || age > TimeSpan.FromSeconds(1);
        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (_gWindow.Opacity > 0) _gWindow.Opacity = 0;
            return;
        }

        if (_gWindow.Opacity <= 0) _gWindow.Opacity = Settings.GForce.ClampedOpacity;

        var lateral = hasData ? packet.AccelerationX / 9.80665f : 0f;
        var longitudinal = hasData ? packet.AccelerationZ / 9.80665f : 0f;

        _gLat = Smooth(_gLat, lateral, Settings.ClampedGForceEma);
        _gLon = Smooth(_gLon, longitudinal, Settings.ClampedGForceEma);

        var currentG = MathF.Sqrt(_gLat * _gLat + _gLon * _gLon);
        var instantG = MathF.Sqrt(lateral * lateral + longitudinal * longitudinal);
        _gPeak = MathF.Max(_gPeak, instantG);

        var frame = new GForceFrame(_gLat, _gLon, currentG, _gPeak);
        if (_gHasFrame && frame.Equals(_gLastFrame)) return;

        _gLastFrame = frame;
        _gHasFrame = true;
        RenderGForce(frame);
    }

    private void TickSuspension()
    {
        if (_suspensionWindow is null || _listener is null || !_suspensionWindow.IsVisible) return;

        var hasData = _listener.Hub.TryGetSnapshot(out var packet, out var age);
        var stale = !hasData || age > TimeSpan.FromSeconds(1);
        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (_suspensionWindow.Opacity > 0) _suspensionWindow.Opacity = 0;
            return;
        }

        if (_suspensionWindow.Opacity <= 0) _suspensionWindow.Opacity = Settings.Suspension.ClampedOpacity;

        var frame = new SuspensionFrame(
            hasData ? Math.Clamp(packet.SuspensionTravelFrontLeft, 0f, 1f) : 0f,
            hasData ? Math.Clamp(packet.SuspensionTravelFrontRight, 0f, 1f) : 0f,
            hasData ? Math.Clamp(packet.SuspensionTravelRearLeft, 0f, 1f) : 0f,
            hasData ? Math.Clamp(packet.SuspensionTravelRearRight, 0f, 1f) : 0f);

        if (_suspensionHasFrame && frame.Equals(_suspensionLastFrame)) return;

        _suspensionLastFrame = frame;
        _suspensionHasFrame = true;
        RenderSuspension(frame);
    }

    private void RenderSuspension(in SuspensionFrame frame)
    {
        if (_suspensionWindow is null) return;

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var settings = Settings.Suspension;
        var dpi = VisualTreeHelper.GetDpi(_suspensionWindow);
        var width = Math.Max(1, (int)Math.Round(SuspensionRenderer.DesignWidth * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(SuspensionRenderer.DesignHeight * settings.ClampedScale * dpi.DpiScaleY));

        if (_suspensionBitmap is null || _suspensionPixelWidth != width || _suspensionPixelHeight != height)
        {
            _suspensionBitmap?.Dispose();
            _suspensionBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _suspensionWriteable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgra32, null);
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

        _suspensionWindow.SetFrame(_suspensionWriteable);
        LastRenderMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void TickTire()
    {
        if (_tireWindow is null || _listener is null || !_tireWindow.IsVisible) return;

        var hasData = _listener.Hub.TryGetSnapshot(out var packet, out var age);
        var stale = !hasData || age > TimeSpan.FromSeconds(1);
        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (_tireWindow.Opacity > 0) _tireWindow.Opacity = 0;
            return;
        }

        if (_tireWindow.Opacity <= 0) _tireWindow.Opacity = Settings.Tire.ClampedOpacity;

        var useF = Settings.Tire.Unit.Equals("F", StringComparison.OrdinalIgnoreCase);
        float Convert(float f) => useF ? f : (f - 32f) * 5f / 9f;

        var frame = new TireFrame(
            hasData ? Convert(packet.TireTempFrontLeft) : 0,
            hasData ? Convert(packet.TireTempFrontRight) : 0,
            hasData ? Convert(packet.TireTempRearLeft) : 0,
            hasData ? Convert(packet.TireTempRearRight) : 0,
            hasData ? MathF.Abs(packet.TireSlipRatioFrontLeft) : 0,
            hasData ? MathF.Abs(packet.TireSlipRatioFrontRight) : 0,
            hasData ? MathF.Abs(packet.TireSlipRatioRearLeft) : 0,
            hasData ? MathF.Abs(packet.TireSlipRatioRearRight) : 0,
            useF ? "F" : "C");

        if (_tireHasFrame && frame.Equals(_tireLastFrame)) return;

        _tireLastFrame = frame;
        _tireHasFrame = true;
        RenderTire(frame);
    }

    private void RenderTire(in TireFrame frame)
    {
        if (_tireWindow is null) return;

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var settings = Settings.Tire;
        var dpi = VisualTreeHelper.GetDpi(_tireWindow);
        var width = Math.Max(1, (int)Math.Round(TireInfoRenderer.DesignWidth * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(TireInfoRenderer.DesignHeight * settings.ClampedScale * dpi.DpiScaleY));

        if (_tireBitmap is null || _tirePixelWidth != width || _tirePixelHeight != height)
        {
            _tireBitmap?.Dispose();
            _tireBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _tireWriteable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgra32, null);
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

        _tireWindow.SetFrame(_tireWriteable);
        LastRenderMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void RenderGForce(in GForceFrame frame)
    {
        if (_gWindow is null) return;

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var settings = Settings.GForce;

        var dpi = VisualTreeHelper.GetDpi(_gWindow);
        var width = Math.Max(1, (int)Math.Round(GForceRenderer.DesignWidth * settings.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(GForceRenderer.DesignHeight * settings.ClampedScale * dpi.DpiScaleY));

        if (_gBitmap is null || _gPixelWidth != width || _gPixelHeight != height)
        {
            _gBitmap?.Dispose();
            _gBitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _gWriteable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgra32, null);
            _gPixelWidth = width;
            _gPixelHeight = height;
        }

        using (var canvas = new SKCanvas(_gBitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / GForceRenderer.DesignWidth, height / GForceRenderer.DesignHeight);
            _gRenderer.Render(canvas, frame.Lateral, frame.Longitudinal, frame.CurrentG, frame.MaxG,
                settings.Color, settings.TrailEnabled, settings.ClampedTrailSeconds, (float)settings.ClampedBackdrop);
        }

        _gWriteable!.WritePixels(new Int32Rect(0, 0, width, height),
            _gBitmap.GetPixels(), _gBitmap.RowBytes * height, _gBitmap.RowBytes);

        _gWindow.SetFrame(_gWriteable);
        LastRenderMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void Render(in HudFrame frame)
    {
        if (_window is null) return;

        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        var dpi = VisualTreeHelper.GetDpi(_window);
        var design = Preset.DesignSize;
        var width = Math.Max(1, (int)Math.Round(design.Width * Settings.Current.ClampedScale * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(design.Height * Settings.Current.ClampedScale * dpi.DpiScaleY));

        if (_bitmap is null || _pixelWidth != width || _pixelHeight != height)
        {
            _bitmap?.Dispose();
            _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _writeable = new WriteableBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Bgra32, null);
            _pixelWidth = width;
            _pixelHeight = height;
        }

        using (var canvas = new SKCanvas(_bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(width / design.Width, height / design.Height);
            Preset.Renderer.Render(canvas, frame, (float)Settings.Current.BackdropOpacity);
        }

        _writeable!.WritePixels(new Int32Rect(0, 0, width, height),
            _bitmap.GetPixels(), _bitmap.RowBytes * height, _bitmap.RowBytes);

        _window.SetFrame(_writeable);

        LastRenderMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }
}
