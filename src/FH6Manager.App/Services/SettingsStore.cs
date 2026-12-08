using System.IO;
using FH6Manager.App.Hud;

namespace FH6Manager.App.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public HudSettings Hud { get; set; } = new();
}

/// <summary>
/// 用户设置的全局入口：文件位于用户配置目录（%APPDATA%\FH6Manager\settings.json），
/// 旧版程序目录 settings.json 会自动迁移。保存失败会触发 <see cref="SaveFailed"/>。
/// </summary>
public static class SettingsStore
{
    private static readonly SettingsFile _file = new(ResolvePath());
    private static string? _migrationError;

    public static string Path => _file.Path;

    public static string? LastError => _file.LastError ?? _migrationError;

    /// <summary>保存失败时携带可读原因，供状态栏/设置页显示。</summary>
    public static event Action<string>? SaveFailed;

    public static AppSettings Current { get; private set; } = new();

    public static void Load()
    {
        _migrationError = null;
        MigrateLegacySettings();

        Current = _file.Load();
        Current.Hud.MigrateLegacyPresetSettings();
    }

    public static void Save()
    {
        if (_file.Save(Current))
        {
            _migrationError = null;
            return;
        }

        SaveFailed?.Invoke(_file.LastError ?? "未知原因");
    }

    private static string ResolvePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root))
            return System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");

        return System.IO.Path.Combine(root, "FH6Manager", "settings.json");
    }

    private static void MigrateLegacySettings()
    {
        if (File.Exists(Path)) return;

        var legacy = System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");
        if (!File.Exists(legacy)) return;

        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.Copy(legacy, Path, overwrite: false);
        }
        catch (Exception ex)
        {
            _migrationError = $"旧版设置迁移失败（{legacy}）：{ex.Message}";
        }
    }
}
