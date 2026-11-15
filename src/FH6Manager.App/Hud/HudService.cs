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

        TelemetryListener listener;
        try
        {
            listener = CreateListener();
        }
        catch (Exception ex)
        {
            LastError = "无法监听 " + Settings.ListenAddress + ":" + Settings.Port + "：" + ex.Message;
            return false;
        }

        _listener = listener;
        _catalog = TryLoadCatalog();
        _drs.Reset();
        _lastCarId = 0;

        var window = new HudWindow(Settings);
        window.ToggleHotkeyPressed += OnToggleHotkey;
        window.EditHotkeyPressed += OnEditHotkey;
        window.PositionChanged += SavePosition;

        _window = window;
        window.Show();
        window.EnsureTopmost();

        _frameIntervalMs = (int)Math.Round(1000.0 / Settings.ClampedFps);
        _lastFrameTimestamp = 0;
        CompositionTarget.Rendering += OnCompositionRendering;

        _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _topmostTimer.Tick += (_, _) => _window?.EnsureTopmost();
        _topmostTimer.Start();

        StateChanged?.Invoke();
        return true;
    }

    public void Stop()
    {
        CompositionTarget.Rendering -= OnCompositionRendering;

        _topmostTimer?.Stop();
        _topmostTimer = null;

        if (_window is not null)
        {
            _window.PositionChanged -= SavePosition;
            _window.Close();
            _window = null;
        }

        _listener?.Dispose();
        _listener = null;

        _bitmap?.Dispose();
        _bitmap = null;
        _writeable = null;
        _pixelWidth = 0;
        _pixelHeight = 0;
        _hasFrame = false;

        StateChanged?.Invoke();
    }

    public void ApplySettings()
    {
        if (_window is null) return;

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

        _window.ApplySettings();
        _window.RebindHotkeys();
        _window.EnsureTopmost();
        StateChanged?.Invoke();
    }

    public void SetPreset(string presetId)
    {
        if (string.Equals(Settings.PresetId, presetId, StringComparison.OrdinalIgnoreCase)) return;

        Settings.PresetId = presetId;
        SettingsStore.Save();
        ApplySettings();
        _window?.ApplyPresetPosition();
        _hasFrame = false;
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

    private void Tick()
    {
        if (_window is null || _listener is null || !_window.IsVisible) return;

        var hasData = _listener.Hub.TryGetSnapshot(out var packet, out var age);

        var stale = !hasData || age > TimeSpan.FromSeconds(1);
        var racing = hasData && packet.IsRaceOn != 0;
        var show = !stale && (racing || Settings.ShowWhenNotRacing);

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
        _smoothedThrottle += (targetThrottle - _smoothedThrottle) * 0.5f;
        _smoothedBrake += (targetBrake - _smoothedBrake) * 0.5f;
        _smoothedRpm += (targetRpm - _smoothedRpm) * 0.65f;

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
                packet.Brake / 255f, packet.Throttle / 255f, delta);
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
