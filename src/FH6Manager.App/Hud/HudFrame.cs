namespace FH6Manager.App.Hud;

/// <summary>HUD 一帧的显示数据（已整形）。</summary>
public readonly record struct HudFrame(
    float SpeedKmh,
    int Rpm,
    float RpmRatio,
    string Gear,
    float Throttle,
    float Brake,
    bool IsRacing,
    string SpeedUnit,
    bool Redline,
    bool Shifting,
    bool Stale,
    bool Blink);
