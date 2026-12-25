namespace FH6Manager.App.Hud;

public sealed class GForceSettings
{
    public bool Enabled { get; set; }
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    public double BackdropOpacity { get; set; } = 0.5;
    public string Color { get; set; } = "#34D399";
    public bool TrailEnabled { get; set; } = true;
    public double TrailSeconds { get; set; } = 0.8;

    public double ClampedScale => HudSettings.ClampFinite(Scale, 0.5, 2.0, 1.0);
    public double ClampedOpacity => HudSettings.ClampFinite(Opacity, 0.4, 1.0, 1.0);
    public double ClampedBackdrop => HudSettings.ClampFinite(BackdropOpacity, 0.0, 1.0, 0.5);
    public double ClampedTrailSeconds => HudSettings.ClampFinite(TrailSeconds, 0.2, 3.0, 0.8);
}
