using System.IO;
using System.Text.Json;
using System.Windows;

namespace FH6Manager.App.Services;

public static class ThemeManager
{
    public const string Dark = "Dark";
    public const string Light = "Light";

    private static string _current = Dark;

    public static string Current => _current;

    public static event Action? Changed;

    public static string SettingsPath { get; } = Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static void Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var json = File.ReadAllText(SettingsPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("theme", out var theme) &&
                theme.ValueKind == JsonValueKind.String &&
                theme.GetString() is { } value)
            {
                Apply(value, persist: false);
            }
        }
        catch (Exception)
        {
            // 配置损坏时使用默认主题
        }
    }

    public static void Apply(string theme, bool persist = true)
    {
        _current = theme.Equals(Light, StringComparison.OrdinalIgnoreCase) ? Light : Dark;

        var uri = new Uri($"Themes/{_current}.xaml", UriKind.Relative);
        var dictionaries = Application.Current.Resources.MergedDictionaries;

        if (dictionaries.Count > 0)
            dictionaries[0] = new ResourceDictionary { Source = uri };
        else
            dictionaries.Add(new ResourceDictionary { Source = uri });

        if (persist) Save();

        Changed?.Invoke();
    }

    private static void Save()
    {
        try
        {
            File.WriteAllText(SettingsPath,
                JsonSerializer.Serialize(new { theme = _current }, new JsonSerializerOptions { WriteIndented = true }),
                new System.Text.UTF8Encoding(false));
        }
        catch (Exception)
        {
            // 程序目录不可写时忽略
        }
    }
}
