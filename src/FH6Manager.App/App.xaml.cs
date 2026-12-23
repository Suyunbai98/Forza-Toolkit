using System.Windows;

namespace FH6Manager.App;

public partial class App : Application
{
    public static string? RootOverride { get; private set; }
    public static string? ScreenshotPath { get; private set; }
    public static string? BackupScreenshotPath { get; private set; }
    public static string? ImportZipPath { get; private set; }
    public static string? ImportScreenshotPath { get; private set; }
    public static bool StartInTuningMode { get; private set; }
    public static int? FilterCarId { get; private set; }
    public static int? SortIndex { get; private set; }
    public static string? ThemeOverride { get; private set; }
    public static string? PageOverride { get; private set; }
    public static string? ViewerScreenshotPath { get; private set; }
    public static double? ZoomOverride { get; private set; }
    public static bool StartHud { get; private set; }
    public static bool StartGForce { get; private set; }
    public static bool ScrollToBottom { get; private set; }
    public static bool PreviewMode { get; private set; }
    public static string? PreviewScreenshotPath { get; private set; }
    public static string? BackdropTestPath { get; private set; }
    public static string? HudScreenshotPath { get; private set; }
    public static string? HudGForceScreenshotPath { get; private set; }
    public static string? HudTireScreenshotPath { get; private set; }
    public static string? HudSuspensionScreenshotPath { get; private set; }
    public static string? PresetOverride { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        for (var i = 0; i < e.Args.Length - 1; i++)
        {
            switch (e.Args[i])
            {
                case "--root": RootOverride = e.Args[i + 1]; break;
                case "--screenshot": ScreenshotPath = e.Args[i + 1]; break;
                case "--screenshot-backup": BackupScreenshotPath = e.Args[i + 1]; break;
                case "--import-zip": ImportZipPath = e.Args[i + 1]; break;
                case "--tuning": StartInTuningMode = true; break;
                case "--filter-car": if (i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], out var carId)) FilterCarId = carId; break;
                case "--sort": if (i + 1 < e.Args.Length && int.TryParse(e.Args[i + 1], out var sortIndex)) SortIndex = sortIndex; break;
                case "--theme": if (i + 1 < e.Args.Length) ThemeOverride = e.Args[i + 1]; break;
                case "--page": if (i + 1 < e.Args.Length) PageOverride = e.Args[i + 1]; break;
                case "--screenshot-viewer": if (i + 1 < e.Args.Length) ViewerScreenshotPath = e.Args[i + 1]; break;
                case "--zoom": if (i + 1 < e.Args.Length && double.TryParse(e.Args[i + 1], out var zoom)) ZoomOverride = zoom; break;
                case "--hud": StartHud = true; break;
                case "--gforce": StartGForce = true; break;
                case "--scroll-bottom": ScrollToBottom = true; break;
                case "--preview": PreviewMode = true; break;
                case "--screenshot-preview": if (i + 1 < e.Args.Length) PreviewScreenshotPath = e.Args[i + 1]; break;
                case "--test-backdrop": if (i + 1 < e.Args.Length) BackdropTestPath = e.Args[i + 1]; break;
                case "--screenshot-hud": if (i + 1 < e.Args.Length) HudScreenshotPath = e.Args[i + 1]; break;
                case "--screenshot-gforce": if (i + 1 < e.Args.Length) HudGForceScreenshotPath = e.Args[i + 1]; break;
                case "--screenshot-tire": if (i + 1 < e.Args.Length) HudTireScreenshotPath = e.Args[i + 1]; break;
                case "--screenshot-susp": if (i + 1 < e.Args.Length) HudSuspensionScreenshotPath = e.Args[i + 1]; break;
                case "--preset": if (i + 1 < e.Args.Length) PresetOverride = e.Args[i + 1]; break;
                case "--screenshot-import": ImportScreenshotPath = e.Args[i + 1]; break;
            }
        }

        if (!string.IsNullOrWhiteSpace(ThemeOverride))
            Services.ThemeManager.Apply(ThemeOverride!, persist: false);
        else
            Services.ThemeManager.Load();

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Hud.HudService.Instance.Dispose(); } catch { /* 退出清理失败不影响关闭 */ }
        try { Hud.HudPreset.DisposeAll(); } catch { /* 全局预设渲染器统一释放 */ }
        base.OnExit(e);
    }
}
