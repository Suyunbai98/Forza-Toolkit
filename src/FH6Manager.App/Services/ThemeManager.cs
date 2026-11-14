using System.Windows;
using FH6Manager.App.Services;

namespace FH6Manager.App.Services;

public static class ThemeManager
{
    public const string Dark = "Dark";
    public const string Light = "Light";

    public static string Current => SettingsStore.Current.Theme;

    public static event Action? Changed;

    public static void Load()
    {
        SettingsStore.Load();
        Apply(Current, persist: false);
    }

    public static void Apply(string theme, bool persist = true)
    {
        var normalized = theme.Equals(Light, StringComparison.OrdinalIgnoreCase) ? Light : Dark;
        SettingsStore.Current.Theme = normalized;

        var uri = new Uri($"Themes/{normalized}.xaml", UriKind.Relative);
        var dictionaries = Application.Current.Resources.MergedDictionaries;

        if (dictionaries.Count > 0)
            dictionaries[0] = new ResourceDictionary { Source = uri };
        else
            dictionaries.Add(new ResourceDictionary { Source = uri });

        if (persist) SettingsStore.Save();

        Changed?.Invoke();
    }
}
