namespace FH6Manager.App.Hud;

/// <summary>HUD 一帧的显示数据（已整形）。</summary>
public readonly record struct HudFrame(
    float SpeedKmh,
    int Rpm,
    float RpmRatio,
    string Gear,
    float Throttle,
    float Brake,
    float Clutch,
    float Handbrake,
    float PowerValue,
    string PowerUnit,
    float TorqueValue,
    float BoostBar,
    bool IsRacing,
    string SpeedUnit,
    bool Redline,
    bool Shifting,
    bool Stale,
    bool Blink,
    bool DrsSupported,
    bool DrsActive);
