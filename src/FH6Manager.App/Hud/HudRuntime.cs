using System.Diagnostics;
using System.Net;
using FH6Manager.App.Hud.Obs;
using FH6Manager.App.Services;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Save;
using FH6Manager.Core.Telemetry;

namespace FH6Manager.App.Hud;

/// <summary>
/// HUD 运行时：协调遥测监听、窗口、渲染循环与预设。
/// 具体职责拆分在 HudTelemetryAdapter / HudWindowManager / HudRenderLoop / HudPresetManager。
/// </summary>
public sealed class HudRuntime : IDisposable
{
    private readonly HudTelemetryAdapter _adapter;
    private readonly HudPresetManager _presets;
    private readonly HudWindowManager _windows;
    private readonly HudRenderLoop _loop = new();
    private readonly HudFrameRenderer _renderer = new();

    private TelemetryListener? _listener;

    private ObsStreamServer? _obsServer;
    private ObsFramePusher? _obsHudPusher;
    private ObsFramePusher? _obsGForcePusher;
    private ObsFramePusher? _obsTirePusher;
    private ObsFramePusher? _obsSuspensionPusher;
    private long _obsHudEpoch;
    private long _obsGForceEpoch;
    private long _obsTireEpoch;
    private long _obsSuspensionEpoch;
    private bool _obsHudShown;
    private bool _obsGForceShown;
    private bool _obsTireShown;
    private bool _obsSuspensionShown;

    private HudFrame _lastFrame;
    private bool _hasFrame;
    private GForceFrame _gLastFrame;
    private bool _gHasFrame;
    private TireFrame _tireLastFrame;
    private bool _tireHasFrame;
    private SuspensionFrame _suspensionLastFrame;
    private bool _suspensionHasFrame;

    private bool _previewWasRunning;

    private long _lastTireTickTimestamp;
    private long _lastSuspensionTickTimestamp;
    private static readonly long SubWindowIntervalTicks = Math.Max(1, (long)(Stopwatch.Frequency / 30.0));

    public HudRuntime()
    {
        _adapter = new HudTelemetryAdapter(() => Settings);
        _presets = new HudPresetManager(() => Settings, SettingsStore.Save);
        _windows = new HudWindowManager(() => Settings, SettingsStore.Save, ResetGForcePeak);
    }

    public event Action? StateChanged;

    public HudSettings Settings => SettingsStore.Current.Hud;

    public HudPreset Preset => _presets.Current;

    public TelemetryHub? Hub => _listener?.Hub;

    public HudWindow? Window => _windows.Main;

    public bool IsRunning => _windows.Main is not null;

    public bool IsPreviewMode { get; private set; }

    public bool IsGForceRunning => _windows.GForce is not null;

    public bool IsTireRunning => _windows.Tire is not null;

    public bool IsSuspensionRunning => _windows.Suspension is not null;

    public SuspensionWindow? SuspensionWindow => _windows.Suspension;

    public TireWindow? TireWindow => _windows.Tire;

    public bool IsAnyRunning => IsRunning || IsGForceRunning || IsTireRunning || IsSuspensionRunning;

    public GForceWindow? GForceWindow => _windows.GForce;

    public string? LastError { get; private set; }

    public double LastRenderMs { get; private set; }

    public bool IsObsRunning => _obsServer is { IsRunning: true };
    public int ObsTotalConnections => _obsServer?.TotalConnections ?? 0;
    public string? ObsError { get; private set; }

    public void AutoStart()
    {
        if (Settings.Enabled) Start();
        if (Settings.ObsEnabled) ApplyObsSettings();
    }

    /// <summary>TelemetryView 的 OBS 开关：可脱离桌面 HUD 独立启动回环服务、遥测监听与离屏渲染循环。</summary>
    public void SetObsEnabled(bool enabled)
    {
        Settings.ObsEnabled = enabled;
        SettingsStore.Save();
        ApplyObsSettings();
    }

    /// <summary>OBS 开关/端口/帧率变更后调用：确保服务与基础设施运行，再统一应用设置。</summary>
    public void ApplyObsSettings()
    {
        if (Settings.ObsEnabled)
        {
            if (EnsureListener())
                StartLoop();
        }

        ApplySettings();

        if (!Settings.ObsEnabled && !IsAnyRunning) StopInfrastructureIfIdle();
        StateChanged?.Invoke();
    }

    public bool Start()
    {
        if (IsRunning) return false;

        LastError = null;

        if (!EnsureListener()) return false;

        _windows.ShowMain();
        StartLoop();

        if (Settings.GForce.Enabled) ShowGForceWindow();
        if (Settings.Tire.Enabled) ShowTireWindow();
        if (Settings.Suspension.Enabled) ShowSuspensionWindow();

        SyncObsServer();
        SyncSurfaces();
        StateChanged?.Invoke();
        return true;
    }

    public void Stop()
    {
        IsPreviewMode = false;

        _windows.CloseAll();
        DisposeSurfaces();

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
            else _windows.CloseGForce();
        }

        SyncSurfaces();
        StateChanged?.Invoke();
    }

    public void SetSuspensionEnabled(bool enabled)
    {
        Settings.Suspension.Enabled = enabled;
        SettingsStore.Save();

        if (IsRunning)
        {
            if (enabled) ShowSuspensionWindow();
            else _windows.CloseSuspension();
        }

        SyncSurfaces();
        StateChanged?.Invoke();
    }

    public void SetTireEnabled(bool enabled)
    {
        Settings.Tire.Enabled = enabled;
        SettingsStore.Save();

        if (IsRunning)
        {
            if (enabled) ShowTireWindow();
            else _windows.CloseTire();
        }

        SyncSurfaces();
        StateChanged?.Invoke();
    }

    public void ResetSuspensionPosition() => _windows.ResetSuspensionPosition();

    public void SaveSuspensionPosition() => _windows.SaveSuspensionPosition();

    public void ResetTirePosition() => _windows.ResetTirePosition();

    public void SaveTirePosition() => _windows.SaveTirePosition();

    public void ResetGForcePosition() => _windows.ResetGForcePosition();

    public void SaveGForcePosition() => _windows.SaveGForcePosition();

    public void ResetGForcePeak()
    {
        _adapter.ResetGForcePeak();
        _gHasFrame = false;
    }

    public void ToggleGForceEditing() => _windows.ToggleGForceEditing();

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
        if (!IsAnyRunning && !Settings.ObsEnabled && _obsServer is null) return;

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

        SyncObsServer();
        _loop.UpdateInterval(FrameIntervalMs());

        var hadGForce = _windows.GForce is not null;
        var hadTire = _windows.Tire is not null;
        var hadSuspension = _windows.Suspension is not null;

        _windows.ApplySettings();

        if (!hadGForce && _windows.GForce is not null)
        {
            _adapter.ResetGForcePeak();
            _gHasFrame = false;
        }

        if (!hadTire && _windows.Tire is not null) _tireHasFrame = false;
        if (!hadSuspension && _windows.Suspension is not null) _suspensionHasFrame = false;

        SyncSurfaces();

        _renderer.ResetGForceTrail();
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
        if (!_presets.SetPreset(presetId)) return;

        ApplySettings();
        _windows.ApplyPresetPosition();
        InvalidateFrames();
        StateChanged?.Invoke();
    }

    public void ResetPosition() => _windows.ResetMainPosition();

    public void SavePosition() => _windows.SaveMainPosition();

    private bool EnsureListener()
    {
        if (_listener is not null) return true;

        try
        {
            _listener = CreateListener();
            _adapter.SetCatalog(TryLoadCatalog());
            return true;
        }
        catch (Exception ex)
        {
            _listener = null;
            LastError = "无法监听 " + Settings.ListenAddress + ":" + Settings.Port + "：" + ex.Message;
            return false;
        }
    }

    private void ShowGForceWindow()
    {
        if (_windows.GForce is null)
        {
            _adapter.ResetGForcePeak();
            _renderer.ResetGForceTrail();
            _gHasFrame = false;
        }

        _windows.ShowGForce();
    }

    private void ShowTireWindow()
    {
        if (_windows.Tire is null) _tireHasFrame = false;
        _windows.ShowTire();
    }

    private void ShowSuspensionWindow()
    {
        if (_windows.Suspension is null) _suspensionHasFrame = false;
        _windows.ShowSuspension();
    }

    private void StartLoop()
    {
        if (_loop.IsAttached) return;

        _loop.Start(FrameIntervalMs(), OnTick);
        _windows.StartTopmostWatch();
    }

    private void StopInfrastructureIfIdle()
    {
        if (IsAnyRunning || Settings.ObsEnabled || _obsServer is not null) return;

        _loop.Stop();
        _windows.StopTopmostWatch();

        _listener?.Dispose();
        _listener = null;
    }

    private int FrameIntervalMs()
    {
        var interval = 1000.0 / Settings.ClampedFps;
        // OBS 可在桌面 HUD 仅 30Hz 时独立以 60Hz 驱动离屏渲染；编码/发送仍由各频道 Pusher 节流。
        if (Settings.ObsEnabled) interval = Math.Min(interval, 1000.0 / Settings.ClampedObsFps);
        return (int)Math.Round(interval);
    }

    private void SyncObsServer()
    {
        if (!Settings.ObsEnabled)
        {
            StopObsServer();
            ObsError = null;
            return;
        }

        var port = Settings.ClampedObsPort;
        if (_obsServer is { IsRunning: true } && _obsServer.Port == port)
        {
            UpdateObsPusherFps();
            return;
        }

        StopObsServer();
        ObsStreamServer? server = null;
        try
        {
            server = new ObsStreamServer();
            server.Start(port);
            _obsServer = server;
            _obsHudPusher = new ObsFramePusher("hud", server) { TargetFps = Settings.ClampedObsFps };
            _obsGForcePusher = new ObsFramePusher("gforce", server) { TargetFps = Settings.ClampedObsFps };
            _obsTirePusher = new ObsFramePusher("tire", server) { TargetFps = Settings.ClampedObsFps };
            _obsSuspensionPusher = new ObsFramePusher("suspension", server) { TargetFps = Settings.ClampedObsFps };
            _renderer.SetObsPushers(_obsHudPusher, _obsGForcePusher, _obsTirePusher, _obsSuspensionPusher);
            ObsError = null;
        }
        catch (Exception ex)
        {
            try { server?.Dispose(); } catch { /* 忽略 */ }
            _obsServer = null;
            ObsError = $"OBS 浏览器源端口 {port} 启动失败（可能被占用）：{ex.Message}";
        }
    }

    private void StopObsServer()
    {
        _renderer.SetObsPushers(null, null, null, null);
        _obsHudPusher?.Dispose();
        _obsHudPusher = null;
        _obsGForcePusher?.Dispose();
        _obsGForcePusher = null;
        _obsTirePusher?.Dispose();
        _obsTirePusher = null;
        _obsSuspensionPusher?.Dispose();
        _obsSuspensionPusher = null;
        _obsServer?.Dispose();
        _obsServer = null;
        _obsHudEpoch = 0;
        _obsGForceEpoch = 0;
        _obsTireEpoch = 0;
        _obsSuspensionEpoch = 0;
        _obsHudShown = false;
        _obsGForceShown = false;
        _obsTireShown = false;
        _obsSuspensionShown = false;
    }

    private void UpdateObsPusherFps()
    {
        var fps = Settings.ClampedObsFps;
        if (_obsHudPusher is not null) _obsHudPusher.TargetFps = fps;
        if (_obsGForcePusher is not null) _obsGForcePusher.TargetFps = fps;
        if (_obsTirePusher is not null) _obsTirePusher.TargetFps = fps;
        if (_obsSuspensionPusher is not null) _obsSuspensionPusher.TargetFps = fps;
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
        var listener = new TelemetryListener(TelemetryParsers.FH6, ParseAddress(), Settings.Port);
        listener.ListenFailed += message => OnListenerFailed(listener, message);
        listener.Start();
        return listener;
    }

    private void OnListenerFailed(TelemetryListener source, string message)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;

        void Apply()
        {
            if (!ReferenceEquals(_listener, source)) return;
            LastError = message;
            StateChanged?.Invoke();
        }

        if (dispatcher is null || dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke(Apply);
    }

    private IPAddress ParseAddress()
    {
        var text = Settings.ListenAddress?.Trim();
        return string.IsNullOrEmpty(text) || !IPAddress.TryParse(text, out var address)
            ? IPAddress.Loopback
            : address;
    }

    private void OnTick()
    {
        TelemetryPacket packet = default;
        var age = TimeSpan.Zero;
        var hasData = _listener is not null && _listener.Hub.TryGetSnapshot(out packet, out age);
        var stale = !hasData || age > TimeSpan.FromSeconds(1);

        // 同一帧四个窗口共用一次快照，避免主/副 HUD 读到不同包；渲染耗时累加进 LastRenderMs。
        var nowTs = Stopwatch.GetTimestamp();
        var totalMs = 0.0;
        totalMs += Tick(packet, hasData, stale);
        totalMs += TickGForce(packet, hasData, stale);

        // 四轮/悬挂信息变化慢，独立降频到 30Hz，降低巡航/怠速 CPU 占用。
        if (nowTs - _lastTireTickTimestamp >= SubWindowIntervalTicks)
        {
            _lastTireTickTimestamp = nowTs;
            totalMs += TickTire(packet, hasData, stale);
        }

        if (nowTs - _lastSuspensionTickTimestamp >= SubWindowIntervalTicks)
        {
            _lastSuspensionTickTimestamp = nowTs;
            totalMs += TickSuspension(packet, hasData, stale);
        }

        LastRenderMs = totalMs;
    }

    private double Tick(in TelemetryPacket packet, bool hasData, bool stale)
    {
        var window = _windows.Main;
        var hasWindow = window is { IsVisible: true };
        var obsActive = _obsServer?.HasSubscribers("hud") == true;
        var obsEpoch = _obsServer?.GetSubscriberEpoch("hud") ?? 0;
        var newSubscriber = obsEpoch != _obsHudEpoch;
        if (newSubscriber)
        {
            _obsHudEpoch = obsEpoch;
            _hasFrame = false; // 新订阅/刷新/额外客户端到达：强制补发当前帧
        }
        if (!obsActive)
        {
            if (_obsHudShown && hasWindow) _hasFrame = false;
            _obsHudShown = false;
        }

        if (!hasWindow && !obsActive) return 0;

        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (hasWindow)
            {
                if (window!.IsEditing) window.SetEditing(false);
                if (window.Opacity > 0) window.Opacity = 0;
            }
            if ((_obsHudShown || newSubscriber) && obsActive)
            {
                _obsHudPusher?.SubmitClear();
                _obsHudShown = false;
                _hasFrame = false;
            }
            return 0;
        }

        if (hasWindow && window!.Opacity <= 0) window.Opacity = Settings.Current.ClampedOpacity;

        var frame = IsPreviewMode && stale
            ? HudPreview.CreateSampleFrame(
                Settings.Units.Equals("mph", StringComparison.OrdinalIgnoreCase) ? "MPH" : "KM/H",
                Settings.PowerUnit)
            : _adapter.BuildFrame(packet, hasData, stale);
        if (_hasFrame && frame.Equals(_lastFrame)) return 0;

        _lastFrame = frame;
        _hasFrame = true;
        if (obsActive) _obsHudShown = true;
        var obsScale = obsActive ? Settings.ClampedObsScale : 0.0;
        return _renderer.RenderMain(hasWindow ? window : null, frame, Preset, Settings.Current, obsScale);
    }

    private double TickGForce(in TelemetryPacket packet, bool hasData, bool stale)
    {
        var window = _windows.GForce;
        var hasWindow = window is { IsVisible: true };
        var obsActive = _obsServer?.HasSubscribers("gforce") == true;
        var obsEpoch = _obsServer?.GetSubscriberEpoch("gforce") ?? 0;
        var newSubscriber = obsEpoch != _obsGForceEpoch;
        if (newSubscriber)
        {
            _obsGForceEpoch = obsEpoch;
            _gHasFrame = false;
        }
        if (!obsActive)
        {
            if (_obsGForceShown && hasWindow) _gHasFrame = false;
            _obsGForceShown = false;
        }

        if (!hasWindow && !obsActive) return 0;

        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (hasWindow)
            {
                if (window!.IsEditing) window.SetEditing(false);
                if (window.Opacity > 0) window.Opacity = 0;
            }
            if ((_obsGForceShown || newSubscriber) && obsActive)
            {
                _obsGForcePusher?.SubmitClear();
                _obsGForceShown = false;
                _gHasFrame = false;
            }
            return 0;
        }

        if (hasWindow && window!.Opacity <= 0) window.Opacity = Settings.GForce.ClampedOpacity;

        var frame = _adapter.BuildGForceFrame(packet, hasData);

        // 车辆静止/匀速时 G 帧可能完全不变，但轨迹点仍在按时间淡出：
        // 只要轨迹还有活动点，就不能因 frame 相同而跳过重绘。
        var trailActive = Settings.GForce.TrailEnabled && _renderer.HasActiveGForceTrail;
        if (_gHasFrame && frame.Equals(_gLastFrame) && !trailActive) return 0;

        _gLastFrame = frame;
        _gHasFrame = true;
        if (obsActive) _obsGForceShown = true;
        var obsScale = obsActive ? Settings.ClampedObsScale : 0.0;
        return _renderer.RenderGForce(hasWindow ? window : null, frame, Settings.GForce, obsScale);
    }

    private double TickSuspension(in TelemetryPacket packet, bool hasData, bool stale)
    {
        var window = _windows.Suspension;
        var hasWindow = window is { IsVisible: true };
        var obsActive = _obsServer?.HasSubscribers("suspension") == true;
        var obsEpoch = _obsServer?.GetSubscriberEpoch("suspension") ?? 0;
        var newSubscriber = obsEpoch != _obsSuspensionEpoch;
        if (newSubscriber)
        {
            _obsSuspensionEpoch = obsEpoch;
            _suspensionHasFrame = false;
        }
        if (!obsActive)
        {
            if (_obsSuspensionShown && hasWindow) _suspensionHasFrame = false;
            _obsSuspensionShown = false;
        }

        if (!hasWindow && !obsActive) return 0;

        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (hasWindow)
            {
                if (window!.IsEditing) window.SetEditing(false);
                if (window.Opacity > 0) window.Opacity = 0;
            }
            if ((_obsSuspensionShown || newSubscriber) && obsActive)
            {
                _obsSuspensionPusher?.SubmitClear();
                _obsSuspensionShown = false;
                _suspensionHasFrame = false;
            }
            return 0;
        }

        if (hasWindow && window!.Opacity <= 0) window.Opacity = Settings.Suspension.ClampedOpacity;

        var frame = _adapter.BuildSuspensionFrame(packet, hasData);
        if (_suspensionHasFrame && frame.Equals(_suspensionLastFrame)) return 0;

        _suspensionLastFrame = frame;
        _suspensionHasFrame = true;
        if (obsActive) _obsSuspensionShown = true;
        var obsScale = obsActive ? Settings.ClampedObsScale : 0.0;
        return _renderer.RenderSuspension(hasWindow ? window : null, frame, Settings.Suspension, obsScale);
    }

    private double TickTire(in TelemetryPacket packet, bool hasData, bool stale)
    {
        var window = _windows.Tire;
        var hasWindow = window is { IsVisible: true };
        var obsActive = _obsServer?.HasSubscribers("tire") == true;
        var obsEpoch = _obsServer?.GetSubscriberEpoch("tire") ?? 0;
        var newSubscriber = obsEpoch != _obsTireEpoch;
        if (newSubscriber)
        {
            _obsTireEpoch = obsEpoch;
            _tireHasFrame = false;
        }
        if (!obsActive)
        {
            if (_obsTireShown && hasWindow) _tireHasFrame = false;
            _obsTireShown = false;
        }

        if (!hasWindow && !obsActive) return 0;

        var racing = hasData && packet.IsRaceOn != 0;
        var show = IsPreviewMode || (!stale && (racing || Settings.ShowWhenNotRacing));

        if (!show)
        {
            if (hasWindow)
            {
                if (window!.IsEditing) window.SetEditing(false);
                if (window.Opacity > 0) window.Opacity = 0;
            }
            if ((_obsTireShown || newSubscriber) && obsActive)
            {
                _obsTirePusher?.SubmitClear();
                _obsTireShown = false;
                _tireHasFrame = false;
            }
            return 0;
        }

        if (hasWindow && window!.Opacity <= 0) window.Opacity = Settings.Tire.ClampedOpacity;

        var frame = _adapter.BuildTireFrame(packet, hasData);
        if (_tireHasFrame && frame.Equals(_tireLastFrame)) return 0;

        _tireLastFrame = frame;
        _tireHasFrame = true;
        if (obsActive) _obsTireShown = true;
        var obsScale = obsActive ? Settings.ClampedObsScale : 0.0;
        return _renderer.RenderTire(hasWindow ? window : null, frame, Settings.Tire, obsScale);
    }

    private void SyncSurfaces()
    {
        if (_windows.Main is null)
        {
            _renderer.DisposeMain();
            _hasFrame = false;
        }

        if (_windows.GForce is null)
        {
            _renderer.DisposeGForce();
            _gHasFrame = false;
        }

        if (_windows.Tire is null)
        {
            _renderer.DisposeTire();
            _tireHasFrame = false;
        }

        if (_windows.Suspension is null)
        {
            _renderer.DisposeSuspension();
            _suspensionHasFrame = false;
        }
    }

    private void DisposeSurfaces()
    {
        _renderer.DisposeAll();
        _hasFrame = false;
        _gHasFrame = false;
        _tireHasFrame = false;
        _suspensionHasFrame = false;
    }

    /// <summary>应用退出时的最终释放：先停掉渲染循环与监听，再释放位图与 Skia 渲染资源。</summary>
    public void Dispose()
    {
        // 必须先切断 CompositionTarget.Rendering 驱动源，防止退出瞬间回调访问已释放的 Skia 资源。
        try { Stop(); } catch { /* 忽略退出时的停止异常 */ }
        try { StopObsServer(); } catch { /* 忽略 OBS 清理异常 */ }
        try { _loop.Stop(); } catch { /* 忽略 */ }
        try { _listener?.Dispose(); } catch { /* 忽略 */ }
        _listener = null;

        _renderer.Dispose();
        _hasFrame = false;
        _gHasFrame = false;
        _tireHasFrame = false;
        _suspensionHasFrame = false;
    }
}
