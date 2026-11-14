using System.Text.Json.Serialization;

namespace FH6Manager.App.Hud;

public sealed class HudSettings
{
    public bool Enabled { get; set; }
    public string ListenAddress { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5300;
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public string? Monitor { get; set; }
    public string PresetId { get; set; } = "racing-classic";
    public double BackdropOpacity { get; set; } = 0.5;
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    public int Fps { get; set; } = 60;
    public string Units { get; set; } = "kmh";
    public string PowerUnit { get; set; } = "kW";
    public bool ShowWhenNotRacing { get; set; } = true;
    public string ToggleHotkey { get; set; } = "F8";
    public string EditHotkey { get; set; } = "F9";
    public string EditModeTrigger { get; set; } = "Hold";

    [JsonIgnore]
    public double ClampedScale => Math.Clamp(Scale, 0.6, 2.0);

    [JsonIgnore]
    public double ClampedOpacity => Math.Clamp(Opacity, 0.5, 1.0);

    [JsonIgnore]
    public int ClampedFps => Fps == 30 ? 30 : 60;

    public HudSettings Clone() => (HudSettings)MemberwiseClone();
}
