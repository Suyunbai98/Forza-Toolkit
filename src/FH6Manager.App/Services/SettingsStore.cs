using System.IO;
using System.Text;
using System.Text.Json;
using FH6Manager.App.Hud;

namespace FH6Manager.App.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public HudSettings Hud { get; set; } = new();
}

/// <summary>程序目录下的 settings.json（主题 + HUD），不可写时静默降级。</summary>
public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        try
        {
            if (!File.Exists(Path)) return;
            var json = File.ReadAllText(Path);
            Current = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
            Current.Hud.MigrateLegacyPresetSettings();
        }
        catch (Exception)
        {
            Current = new AppSettings();
        }
    }

    public static void Save()
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            File.WriteAllText(Path, JsonSerializer.Serialize(Current, Options), new UTF8Encoding(false));
        }
        catch (Exception)
        {
            // 程序目录只读时忽略
        }
    }
}
