using System.IO;
using FH6Manager.App.Hud;

namespace FH6Manager.App.Services;

public sealed class AppSettings
{
    public const string LiveryDoubleClickViewLarge = "ViewLarge";
    public const string LiveryDoubleClickView3D = "View3D";

    private string _liveryDoubleClickAction = LiveryDoubleClickViewLarge;
    private int _viewer3DResolution = 2048;

    public string Theme { get; set; } = "Dark";
    public bool CompactLiveryBadges { get; set; }
    public bool SoftwareRendering { get; set; }
    public string LiveryDoubleClickAction
    {
        get => _liveryDoubleClickAction;
        set => _liveryDoubleClickAction = NormalizeLiveryDoubleClickAction(value);
    }
    public string? GameInstallDirectory { get; set; }
    public int Viewer3DResolution
    {
        get => _viewer3DResolution;
        set => _viewer3DResolution = NormalizeViewer3DResolution(value);
    }
    public HudSettings Hud { get; set; } = new();
    public InGameNavigationSettings InGame { get; set; } = new();
    public UpdateSettings Update { get; set; } = new();

    public static string NormalizeLiveryDoubleClickAction(string? value) =>
        string.Equals(value?.Trim(), LiveryDoubleClickView3D, StringComparison.OrdinalIgnoreCase)
            ? LiveryDoubleClickView3D
            : LiveryDoubleClickViewLarge;

    public static int NormalizeViewer3DResolution(int value) => value switch
    {
        1024 => 1024,
        4096 => 4096,
        _ => 2048,
    };
}

/// <summary>用户可控的更新偏好（大体积 Release 日志与 ETag 独立存放在 cache/update-cache.json）。</summary>
public sealed class UpdateSettings
{
    public bool AutoCheckUpdates { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }
}

/// <summary>游戏内涂装定位的参数（行数/官赠偏移/发键节奏），默认值见 V1.0.8 方案。</summary>
public sealed class InGameNavigationSettings
{
    public int MyDesignsRows { get; set; } = 2;
    public int ServerLiveriesOffset { get; set; }
    public int NavSwitchDelayMs { get; set; } = 500;
    public int NavKeyHoldMs { get; set; } = 35;
    public int NavKeyIntervalMs { get; set; } = 55;
    public int NavWrapDelayMs { get; set; } = 180;
    public int NavTurnDelayMs { get; set; } = 100;
    public bool NavParkCursor { get; set; } = true;

    public InGameNavigationTiming Snapshot() => new(
        Math.Clamp(MyDesignsRows, 1, 3),
        Math.Clamp(ServerLiveriesOffset, 0, 50),
        Math.Clamp(NavSwitchDelayMs, 50, 5000),
        Math.Clamp(NavKeyHoldMs, 10, 500),
        Math.Clamp(NavKeyIntervalMs, 15, 2000),
        Math.Clamp(NavWrapDelayMs, 0, 2000),
        Math.Clamp(NavTurnDelayMs, 0, 2000),
        NavParkCursor);
}

public readonly record struct InGameNavigationTiming(
    int Rows,
    int ServerLiveriesOffset,
    int SwitchDelayMs,
    int KeyHoldMs,
    int KeyIntervalMs,
    int WrapDelayMs,
    int TurnDelayMs,
    bool ParkCursor);

/// <summary>
/// 用户设置的全局入口：文件放在软件自身目录（与 FH6Manager.exe 同目录的 settings.json），
/// 不写入 C 盘用户目录。V1.0.3 的 %APPDATA% 设置会自动迁移回来。
/// 保存失败会触发 <see cref="SaveFailed"/>，由状态栏/设置页显示原因。
/// </summary>
public static class SettingsStore
{
    private static readonly SettingsFile _file = new(ResolvePath());
    private static readonly object _debounceGate = new();
    private static Timer? _debounceTimer;
    private static bool _hasPendingSave;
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
        if (Current.Hud is null) Current.Hud = new HudSettings();
        Current.Hud.MigrateLegacyPresetSettings();
        if (Current.InGame is null) Current.InGame = new InGameNavigationSettings();
        if (Current.Update is null) Current.Update = new UpdateSettings();
    }

    public static void Save()
    {
        lock (_debounceGate)
        {
            _hasPendingSave = false;
            _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        SaveImmediate();
    }

    /// <summary>合并高频写盘（如滑块拖动），延迟 delayMs 后异步落盘，避免 UI 线程频繁 FlushFileBuffers 卡顿。</summary>
    public static void SaveDebounced(int delayMs = 300)
    {
        lock (_debounceGate)
        {
            _hasPendingSave = true;
            if (_debounceTimer is null)
                _debounceTimer = new Timer(_ => FlushPendingSave(), null, delayMs, Timeout.Infinite);
            else
                _debounceTimer.Change(delayMs, Timeout.Infinite);
        }
    }

    /// <summary>立即落盘挂起的防抖保存（应用退出时无条件调用）。</summary>
    public static void FlushPendingSave()
    {
        lock (_debounceGate)
        {
            if (!_hasPendingSave) return;
            _hasPendingSave = false;
            _debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        SaveImmediate();
    }

    private static void SaveImmediate()
    {
        if (_file.Save(Current))
        {
            _migrationError = null;
            return;
        }

        var error = _file.LastError ?? "未知原因";
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            SaveFailed?.Invoke(error);
        else
            dispatcher.BeginInvoke(() => SaveFailed?.Invoke(error));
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
