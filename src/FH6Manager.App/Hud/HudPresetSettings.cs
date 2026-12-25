namespace FH6Manager.App.Hud;

/// <summary>每个预设独立的显示设置（位置 / 缩放 / 透明度 / 底板）。</summary>
public sealed class HudPresetSettings
{
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    public double BackdropOpacity { get; set; } = 0.5;

    public double ClampedScale => HudSettings.ClampFinite(Scale, 0.6, 2.0, 1.0);

    public double ClampedOpacity => HudSettings.ClampFinite(Opacity, 0.5, 1.0, 1.0);

    public double ClampedBackdrop => HudSettings.ClampFinite(BackdropOpacity, 0.0, 1.0, 0.5);
}
