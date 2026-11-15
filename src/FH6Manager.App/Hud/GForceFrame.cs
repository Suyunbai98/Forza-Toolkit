namespace FH6Manager.App.Hud;

public readonly record struct GForceFrame(
    float Lateral,
    float Longitudinal,
    float PeakLateral,
    float PeakLongitudinal);
