using FH6Manager.App.Services;
using FH6Manager.Core.Telemetry;

namespace FH6Manager.App.Hud;

/// <summary>
/// HUD 对外的稳定入口（单例门面）。
/// 实际职责已拆分：生命周期与编排在 <see cref="HudRuntime"/>，
/// 遥测转换在 <see cref="HudTelemetryAdapter"/>，窗口在 <see cref="HudWindowManager"/>，
/// 节拍在 <see cref="HudRenderLoop"/>，预设在 <see cref="HudPresetManager"/>。
/// </summary>
public sealed class HudService : IDisposable
{
    public static HudService Instance { get; } = new();

    private readonly HudRuntime _runtime = new();

    private bool _disposed;

    private HudService()
    {
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _runtime.Dispose();
    }

    public event Action? StateChanged
    {
        add => _runtime.StateChanged += value;
        remove => _runtime.StateChanged -= value;
    }

    public HudSettings Settings => _runtime.Settings;

    public HudPreset Preset => _runtime.Preset;

    public TelemetryHub? Hub => _runtime.Hub;

    public HudWindow? Window => _runtime.Window;

    public bool IsRunning => _runtime.IsRunning;

    public bool IsPreviewMode => _runtime.IsPreviewMode;

    public bool IsGForceRunning => _runtime.IsGForceRunning;

    public bool IsTireRunning => _runtime.IsTireRunning;

    public bool IsSuspensionRunning => _runtime.IsSuspensionRunning;

    public SuspensionWindow? SuspensionWindow => _runtime.SuspensionWindow;

    public TireWindow? TireWindow => _runtime.TireWindow;

    public GForceWindow? GForceWindow => _runtime.GForceWindow;

    public bool IsAnyRunning => _runtime.IsAnyRunning;

    public string? LastError => _runtime.LastError;

    public double LastRenderMs => _runtime.LastRenderMs;

    public bool IsObsRunning => _runtime.IsObsRunning;

    public int ObsTotalConnections => _runtime.ObsTotalConnections;

    public string? ObsError => _runtime.ObsError;

    public void SetObsEnabled(bool enabled) => _runtime.SetObsEnabled(enabled);

    public void ApplyObsSettings() => _runtime.ApplyObsSettings();

    public void AutoStart() => _runtime.AutoStart();

    public bool Start() => _runtime.Start();

    public void Stop() => _runtime.Stop();

    public void SetGForceEnabled(bool enabled) => _runtime.SetGForceEnabled(enabled);

    public void SetSuspensionEnabled(bool enabled) => _runtime.SetSuspensionEnabled(enabled);

    public void SetTireEnabled(bool enabled) => _runtime.SetTireEnabled(enabled);

    public void SaveSuspensionPosition() => _runtime.SaveSuspensionPosition();

    public void ResetSuspensionPosition() => _runtime.ResetSuspensionPosition();

    public void SaveTirePosition() => _runtime.SaveTirePosition();

    public void ResetTirePosition() => _runtime.ResetTirePosition();

    public void ResetGForcePeak() => _runtime.ResetGForcePeak();

    public bool TogglePreview() => _runtime.TogglePreview();

    public void ExitPreview() => _runtime.ExitPreview();

    public void ApplySettings() => _runtime.ApplySettings();

    public void InvalidateFrames() => _runtime.InvalidateFrames();

    public void SetPreset(string presetId) => _runtime.SetPreset(presetId);

    public void ResetPosition() => _runtime.ResetPosition();

    public void SavePosition() => _runtime.SavePosition();

    public void ToggleGForceEditing() => _runtime.ToggleGForceEditing();

    public void ResetGForcePosition() => _runtime.ResetGForcePosition();

    public void SaveGForcePosition() => _runtime.SaveGForcePosition();
}
