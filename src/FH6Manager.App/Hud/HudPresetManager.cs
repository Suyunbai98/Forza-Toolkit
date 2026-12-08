namespace FH6Manager.App.Hud;

/// <summary>预设解析、切换与持久化。</summary>
public interface IHudPresetManager
{
    HudPreset Current { get; }

    /// <summary>切换预设并保存；已经在该预设时返回 false。</summary>
    bool SetPreset(string presetId);
}

public sealed class HudPresetManager : IHudPresetManager
{
    private readonly Func<HudSettings> _settings;
    private readonly Action _save;

    public HudPresetManager(Func<HudSettings> settings, Action save)
    {
        _settings = settings;
        _save = save;
    }

    public HudPreset Current => HudPreset.Get(_settings().PresetId);

    public bool SetPreset(string presetId)
    {
        var settings = _settings();
        if (string.Equals(settings.PresetId, presetId, StringComparison.OrdinalIgnoreCase))
            return false;

        settings.PresetId = presetId;
        _save();
        return true;
    }
}
