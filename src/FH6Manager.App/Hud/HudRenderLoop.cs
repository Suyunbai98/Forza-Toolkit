using System.Diagnostics;
using System.Windows.Media;

namespace FH6Manager.App.Hud;

/// <summary>渲染节拍：订阅 CompositionTarget.Rendering，按目标帧率节流后触发回调。</summary>
public interface IHudRenderLoop
{
    bool IsAttached { get; }
    int FrameIntervalMs { get; }
    void Start(int frameIntervalMs, Action tick);
    void UpdateInterval(int frameIntervalMs);
    void Stop();
}

public sealed class HudRenderLoop : IHudRenderLoop
{
    private Action? _tick;
    private long _lastTimestamp;
    private int _frameIntervalMs = 16;

    public bool IsAttached => _tick is not null;

    public int FrameIntervalMs => _frameIntervalMs;

    public void Start(int frameIntervalMs, Action tick)
    {
        if (_tick is not null) return;

        _frameIntervalMs = Math.Max(1, frameIntervalMs);
        _lastTimestamp = 0;
        _tick = tick;
        CompositionTarget.Rendering += OnRendering;
    }

    public void UpdateInterval(int frameIntervalMs) =>
        _frameIntervalMs = Math.Max(1, frameIntervalMs);

    public void Stop()
    {
        if (_tick is null) return;

        CompositionTarget.Rendering -= OnRendering;
        _tick = null;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        if (_lastTimestamp != 0)
        {
            var gapMs = Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalMilliseconds;
            if (gapMs < _frameIntervalMs) return;
        }

        _lastTimestamp = now;
        _tick?.Invoke();
    }
}
