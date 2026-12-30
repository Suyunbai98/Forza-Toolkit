using System.Globalization;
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
    public static bool SoftwareRenderingOverride { get; private set; }
    public static bool NativeChromeOverride { get; private set; }
    public static string? UpdatedToVersion { get; private set; }

    internal static bool IsAutomationRun =>
        !string.IsNullOrWhiteSpace(ScreenshotPath) ||
        !string.IsNullOrWhiteSpace(BackupScreenshotPath) ||
        !string.IsNullOrWhiteSpace(ImportScreenshotPath) ||
        !string.IsNullOrWhiteSpace(ViewerScreenshotPath) ||
        !string.IsNullOrWhiteSpace(PreviewScreenshotPath) ||
        !string.IsNullOrWhiteSpace(BackdropTestPath) ||
        !string.IsNullOrWhiteSpace(HudScreenshotPath) ||
        !string.IsNullOrWhiteSpace(HudGForceScreenshotPath) ||
        !string.IsNullOrWhiteSpace(HudTireScreenshotPath) ||
        !string.IsNullOrWhiteSpace(HudSuspensionScreenshotPath);

    internal static void ParseArgs(string[] args)
    {
        RootOverride = null;
        ScreenshotPath = null;
        BackupScreenshotPath = null;
        ImportZipPath = null;
        ImportScreenshotPath = null;
        StartInTuningMode = false;
        FilterCarId = null;
        SortIndex = null;
        ThemeOverride = null;
        PageOverride = null;
        ViewerScreenshotPath = null;
        ZoomOverride = null;
        StartHud = false;
        StartGForce = false;
        ScrollToBottom = false;
        PreviewMode = false;
        PreviewScreenshotPath = null;
        BackdropTestPath = null;
        HudScreenshotPath = null;
        HudGForceScreenshotPath = null;
        HudTireScreenshotPath = null;
        HudSuspensionScreenshotPath = null;
        PresetOverride = null;
        SoftwareRenderingOverride = false;
        NativeChromeOverride = false;
        UpdatedToVersion = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--root": if (TryTakeArg(args, ref i, out var root)) RootOverride = root; break;
                case "--screenshot": if (TryTakeArg(args, ref i, out var ss)) ScreenshotPath = ss; break;
                case "--screenshot-backup": if (TryTakeArg(args, ref i, out var bss)) BackupScreenshotPath = bss; break;
                case "--import-zip": if (TryTakeArg(args, ref i, out var zip)) ImportZipPath = zip; break;
                case "--tuning": StartInTuningMode = true; break;
                case "--filter-car": if (TryTakeArg(args, ref i, out var carText) && int.TryParse(carText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var carId)) FilterCarId = carId; break;
                case "--sort": if (TryTakeArg(args, ref i, out var sortText) && int.TryParse(sortText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sortIndex)) SortIndex = sortIndex; break;
                case "--theme": if (TryTakeArg(args, ref i, out var theme)) ThemeOverride = theme; break;
                case "--page": if (TryTakeArg(args, ref i, out var page)) PageOverride = page; break;
                case "--screenshot-viewer": if (TryTakeArg(args, ref i, out var vss)) ViewerScreenshotPath = vss; break;
                case "--zoom": if (TryTakeArg(args, ref i, out var zoomText) && double.TryParse(zoomText, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom) && double.IsFinite(zoom)) ZoomOverride = zoom; break;
                case "--hud": StartHud = true; break;
                case "--gforce": StartGForce = true; break;
                case "--scroll-bottom": ScrollToBottom = true; break;
                case "--preview": PreviewMode = true; break;
                case "--screenshot-preview": if (TryTakeArg(args, ref i, out var pss)) PreviewScreenshotPath = pss; break;
                case "--test-backdrop": if (TryTakeArg(args, ref i, out var bd)) BackdropTestPath = bd; break;
                case "--screenshot-hud": if (TryTakeArg(args, ref i, out var hss)) HudScreenshotPath = hss; break;
                case "--screenshot-gforce": if (TryTakeArg(args, ref i, out var gss)) HudGForceScreenshotPath = gss; break;
                case "--screenshot-tire": if (TryTakeArg(args, ref i, out var tss)) HudTireScreenshotPath = tss; break;
                case "--screenshot-susp": if (TryTakeArg(args, ref i, out var sss)) HudSuspensionScreenshotPath = sss; break;
                case "--preset": if (TryTakeArg(args, ref i, out var preset)) PresetOverride = preset; break;
                case "--screenshot-import": if (TryTakeArg(args, ref i, out var iss)) ImportScreenshotPath = iss; break;
                case "--software": SoftwareRenderingOverride = true; break;
                case "--native-chrome": NativeChromeOverride = true; break;
                case "--updated-to": if (TryTakeArg(args, ref i, out var updatedTo)) UpdatedToVersion = updatedTo; break;
            }
        }
    }

    internal static bool ShouldUseSoftwareRendering(bool settingValue, string? envValue = null)
    {
        if (SoftwareRenderingOverride || settingValue) return true;
        var env = envValue ?? Environment.GetEnvironmentVariable("FH6_SOFTWARE_RENDER");
        return string.Equals(env?.Trim(), "1", StringComparison.Ordinal) ||
               string.Equals(env?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryTakeArg(string[] args, ref int i, out string val)
    {
        if (i + 1 < args.Length)
        {
            val = args[++i];
            return true;
        }

        val = string.Empty;
        return false;
    }

    private static int _handlingDispatcherCrash;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 最先注册全局未捕获异常监听，确保启动阶段与后台线程闪退均有日志落盘。
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        ParseArgs(e.Args);

        Services.SettingsStore.Load();

        // 在任意窗口创建前应用 WPF 软渲染兼容模式（--software / FH6_SOFTWARE_RENDER=1 / 设置项），规避 D3D9/MPO/G-SYNC 卡死。
        var useSoftwareRendering = ShouldUseSoftwareRendering(Services.SettingsStore.Current.SoftwareRendering);
        if (useSoftwareRendering)
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        Services.StartupDiagnostics.BeginSession(useSoftwareRendering);
        Services.StartupDiagnostics.StartUiStallWatchdog(Dispatcher);

        if (!string.IsNullOrWhiteSpace(ThemeOverride))
            Services.ThemeManager.Apply(ThemeOverride!, persist: false);
        else
            Services.ThemeManager.Apply(Services.SettingsStore.Current.Theme, persist: false);

        base.OnStartup(e);
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        var logged = Services.CrashLogger.TryLog("DispatcherUnhandledException", e.Exception);
        if (Interlocked.Exchange(ref _handlingDispatcherCrash, 1) == 0)
        {
            try
            {
                var logHint = logged
                    ? $"\n\n详细堆栈已写入：\n{Services.CrashLogger.DefaultLogPath}"
                    : string.Empty;
                MessageBox.Show(
                    $"程序遇到未预期错误：{e.Exception.Message}{logHint}",
                    "FH6 工具箱 · 错误提示",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception) { /* 弹窗失败忽略 */ }
            finally
            {
                Interlocked.Exchange(ref _handlingDispatcherCrash, 0);
            }
        }

        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString() ?? "Unknown unhandled exception");
        Services.CrashLogger.TryLog($"AppDomain.UnhandledException(Terminating={e.IsTerminating})", ex);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Services.CrashLogger.TryLog("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Services.StartupDiagnostics.StopWatchdog(); } catch { /* 忽略 */ }
        try { Services.ThumbnailCacheWriter.Stop(timeoutMs: 500); } catch { /* 退出清理失败不影响关闭 */ }
        try { Services.SettingsStore.FlushPendingSave(); } catch { /* 退出清理失败不影响关闭 */ }
        try { Hud.HudService.Instance.Dispose(); } catch { /* 退出清理失败不影响关闭 */ }
        try { Hud.HudPreset.DisposeAll(); } catch { /* 全局预设渲染器统一释放 */ }
        base.OnExit(e);
    }
}
