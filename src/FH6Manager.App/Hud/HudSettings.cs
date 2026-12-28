using System.Text.Json.Serialization;

namespace FH6Manager.App.Hud;

public sealed class HudSettings
{
    public bool Enabled { get; set; }
    public string ListenAddress { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5300;
    public int Fps { get; set; } = 60;
    public string Units { get; set; } = "kmh";
    public string PowerUnit { get; set; } = "kW";
    public bool ShowWhenNotRacing { get; set; } = true;
    public string ToggleHotkey { get; set; } = "F8";
    public string EditHotkey { get; set; } = "F9";
    public string EditModeTrigger { get; set; } = "Hold";
    public string GForceResetHotkey { get; set; } = "F10";
    public double ThrottleEma { get; set; } = 0.5;
    public double RpmEma { get; set; } = 0.65;
    public double GForceEma { get; set; } = 0.35;
    public string PresetId { get; set; } = "racing-classic";

    // OBS 浏览器源（默认关闭，零后台端口占用）
    public bool ObsEnabled { get; set; }
    public int ObsPort { get; set; } = 18560;
    public int ObsFps { get; set; } = 30;
    public int ObsScale { get; set; } = 2;

    /// <summary>按预设 ID 保存的显示设置。</summary>
    public Dictionary<string, HudPresetSettings> Presets { get; set; } = new();

    public GForceSettings GForce { get; set; } = new();
    public TireSettings Tire { get; set; } = new();
    public SuspensionSettings Suspension { get; set; } = new();

    // 旧版本共享字段，仅用于迁移
    public double X { get; set; } = double.NaN;
    public double Y { get; set; } = double.NaN;
    public double Scale { get; set; } = 1.0;
    public double Opacity { get; set; } = 1.0;
    public double BackdropOpacity { get; set; } = 0.5;

    public int ClampedFps => Fps == 30 ? 30 : 60;
    public int ClampedObsPort => Math.Clamp(ObsPort, 1024, 65535);
    public int ClampedObsFps => ObsFps == 60 ? 60 : 30;

    [JsonIgnore]
    public int ClampedObsScale => ObsScale is 1 or 2 or 3 ? ObsScale : 2;

    public double ClampedThrottleEma => ClampFinite(ThrottleEma, 0.0, 1.0, 0.5);
    public double ClampedRpmEma => ClampFinite(RpmEma, 0.0, 1.0, 0.65);
    public double ClampedGForceEma => ClampFinite(GForceEma, 0.0, 1.0, 0.35);

    internal static double ClampFinite(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    public HudPresetSettings Current => For(PresetId);

    public HudPresetSettings For(string? presetId = null)
    {
        var id = string.IsNullOrWhiteSpace(presetId) ? PresetId : presetId;

        if (!Presets.TryGetValue(id, out var settings))
        {
            settings = new HudPresetSettings();
            if (string.Equals(id, "aero-curve", StringComparison.OrdinalIgnoreCase))
                settings.BackdropOpacity = 0.78;
            Presets[id] = settings;
        }

        return settings;
    }

    public void MigrateLegacyPresetSettings()
    {
        if (Presets.Count > 0) return;

        Presets[PresetId] = new HudPresetSettings
        {
            X = X,
            Y = Y,
            Scale = Scale,
            Opacity = Opacity,
            BackdropOpacity = BackdropOpacity,
        };
    }

    public HudSettings Clone() => (HudSettings)MemberwiseClone();
}
