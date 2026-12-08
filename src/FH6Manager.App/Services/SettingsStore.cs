using System.IO;
using FH6Manager.App.Hud;

namespace FH6Manager.App.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "Dark";
    public HudSettings Hud { get; set; } = new();
}

/// <summary>
/// 用户设置的全局入口：文件放在软件自身目录（与 FH6Manager.exe 同目录的 settings.json），
/// 不写入 C 盘用户目录。V1.0.3 的 %APPDATA% 设置会自动迁移回来。
/// 保存失败会触发 <see cref="SaveFailed"/>，由状态栏/设置页显示原因。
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

    private static string ResolvePath() =>
        System.IO.Path.Combine(AppContext.BaseDirectory, "settings.json");

    private static void MigrateLegacySettings()
    {
        if (File.Exists(Path)) return;

        // V1.0.3 曾把设置放到 %APPDATA%；按“不往 C 盘存数据”的规则迁回软件目录。
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData)) return;

        var previous = System.IO.Path.Combine(appData, "FH6Manager", "settings.json");
        if (!File.Exists(previous)) return;

        try
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.Copy(previous, Path, overwrite: false);
        }
        catch (Exception ex)
        {
            _migrationError = $"旧版设置迁移失败（{previous}）：{ex.Message}";
        }
    }
}
