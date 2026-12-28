using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FH6Manager.App.Hud;
using FH6Manager.App.ViewModels;
using FH6Manager.App.Views;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;

namespace FH6Manager.App.Services;

/// <summary>
/// 启动流程：命令行覆盖项、页面导航、HUD 启动与截图验证。
/// 从 MainWindow 的 Loaded 中抽出，窗口代码只负责调用一次。
/// </summary>
public sealed class StartupCoordinator
{
    private readonly Window _window;
    private readonly FrameworkElement _shell;
    private readonly MainViewModel _viewModel;

    public StartupCoordinator(Window window, FrameworkElement shell, MainViewModel viewModel)
    {
        _window = window;
        _shell = shell;
        _viewModel = viewModel;
    }

    public async Task RunAsync()
    {
        if (!string.IsNullOrWhiteSpace(App.PresetOverride))
        {
            SettingsStore.Current.Hud.PresetId = ResolvePresetOverride(App.PresetOverride!);
            SettingsStore.Save();
        }

        await _viewModel.InitializeAsync(App.RootOverride);
        if (App.StartInTuningMode) await _viewModel.SwitchModeAsync(false);

        if (!string.IsNullOrWhiteSpace(App.PageOverride))
            await _viewModel.NavigateToAsync(App.PageOverride!);

        if (!string.IsNullOrWhiteSpace(App.BackdropTestPath))
        {
            await RunBackdropTestAsync(App.BackdropTestPath!);
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.PreviewScreenshotPath))
        {
            HudService.Instance.TogglePreview();
            await Task.Delay(1500);
            if (HudService.Instance.Window is { } previewWindow)
                ScreenshotService.CaptureWindow(previewWindow, App.PreviewScreenshotPath!);
            HudService.Instance.Stop();
            Application.Current.Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.HudSuspensionScreenshotPath))
        {
            HudService.Instance.Start();
            HudService.Instance.Settings.Suspension.Enabled = true;
            HudService.Instance.ApplySettings();
            await Task.Delay(1500);
            if (HudService.Instance.SuspensionWindow is { } suspensionWindow)
                ScreenshotService.CaptureWindow(suspensionWindow, App.HudSuspensionScreenshotPath!);
            HudService.Instance.Stop();
            Application.Current.Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.HudTireScreenshotPath))
        {
            HudService.Instance.Start();
            HudService.Instance.Settings.Tire.Enabled = true;
            HudService.Instance.ApplySettings();
            await Task.Delay(1500);
            if (HudService.Instance.TireWindow is { } tireWindow)
                ScreenshotService.CaptureWindow(tireWindow, App.HudTireScreenshotPath!);
            HudService.Instance.Stop();
            Application.Current.Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.HudGForceScreenshotPath))
        {
            HudService.Instance.Start();
            HudService.Instance.Settings.GForce.Enabled = true;
            HudService.Instance.ApplySettings();
            await Task.Delay(1500);
            if (HudService.Instance.GForceWindow is { } gWindow)
                ScreenshotService.CaptureWindow(gWindow, App.HudGForceScreenshotPath!);
            HudService.Instance.Stop();
            Application.Current.Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.HudScreenshotPath))
        {
            HudService.Instance.Start();
            await Task.Delay(1500);
            if (HudService.Instance.Window is { } hudWindow)
                ScreenshotService.CaptureWindow(hudWindow, App.HudScreenshotPath!);
            HudService.Instance.Stop();
            Application.Current.Shutdown();
            return;
        }

        if (App.PreviewMode) HudService.Instance.TogglePreview();
        if (App.StartHud || App.StartGForce) HudService.Instance.Start();
        else HudService.Instance.AutoStart();
        if (App.StartGForce)
        {
            HudService.Instance.Settings.GForce.Enabled = true;
            HudService.Instance.ApplySettings();
        }

        _viewModel.ApplyStartupOverrides(App.ZoomOverride, App.SortIndex, App.FilterCarId);

        if (!string.IsNullOrWhiteSpace(App.ImportZipPath) && !string.IsNullOrWhiteSpace(App.ImportScreenshotPath))
        {
            await ShowImportScreenshotAsync(App.ImportZipPath!, App.ImportScreenshotPath!);
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.BackupScreenshotPath))
        {
            await _viewModel.NavigateToAsync("backup");
            await Task.Delay(500);
            ScreenshotService.CaptureWindow(_window, App.BackupScreenshotPath!);
            Application.Current.Shutdown();
            return;
        }

        if (!string.IsNullOrWhiteSpace(App.ViewerScreenshotPath) &&
            _viewModel.Selected?.Item.ThumbnailPath is { } viewerPath)
        {
            var viewer = new ImageViewerWindow(viewerPath, _viewModel.Selected.Item.DisplayTitle) { Owner = _window };
            viewer.Show();
            await Task.Delay(900);
            ScreenshotService.CaptureWindow(viewer, App.ViewerScreenshotPath!);
            viewer.Close();
            Application.Current.Shutdown();
            return;
        }

        if (App.ScrollToBottom)
        {
            if (FindChild<TelemetryView>(_window) is { } tv && FindChild<ScrollViewer>(tv) is { } sv)
                sv.ScrollToEnd();
            if (FindChild<Views.SettingsView>(_window) is { } settings && FindChild<ScrollViewer>(settings) is { } ssv)
                ssv.ScrollToEnd();
            await Task.Delay(400);
        }

        if (!string.IsNullOrWhiteSpace(App.ScreenshotPath))
            await CaptureShellAndExitAsync(App.ScreenshotPath!);
    }

    private async Task RunBackdropTestAsync(string path)
    {
        HudService.Instance.TogglePreview();
        SettingsStore.Current.Hud.PresetId = "f1-classic";
        HudService.Instance.Settings.Current.BackdropOpacity = 0.0;
        HudService.Instance.ApplySettings();
        await Task.Delay(800);
        if (HudService.Instance.Window is { } windowA)
            ScreenshotService.CaptureWindow(windowA, path.Replace(".png", "-a.png"));

        HudService.Instance.Settings.Current.BackdropOpacity = 1.0;
        HudService.Instance.ApplySettings();
        await Task.Delay(500);
        if (HudService.Instance.Window is { } windowB)
            ScreenshotService.CaptureWindow(windowB, path.Replace(".png", "-b.png"));

        HudService.Instance.Stop();
        Application.Current.Shutdown();
    }

    private async Task ShowImportScreenshotAsync(string zip, string png)
    {
        var catalog = CarCatalog.LoadDefault();
        var read = LiveryArchive.Read(zip);
        var window = new ImportPreviewWindow(read.Packages, read.Errors, catalog,
            _viewModel.SelectedProfile?.Location.ContainersRoot) { Owner = _window };
        window.Show();
        await Task.Delay(900);
        ScreenshotService.CaptureWindow(window, png);
        window.Close();
        Application.Current.Shutdown();
    }

    private async Task CaptureShellAndExitAsync(string path)
    {
        await Task.Delay(1800);

        ScreenshotService.Capture(_shell, path);
        Console.WriteLine($"screenshot: {Path.GetFullPath(path)}");
        Application.Current.Shutdown();
    }

    internal static string ResolvePresetOverride(string raw)
    {
        var trimmed = raw.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "1" or "竞速经典" => "racing-classic",
            "2" or "详实信息" => "detailed-info",
            "3" or "现代f1" => "f1-classic",
            "4" or "流光弧影" or "aero-curve" => "aero-curve",
            _ => trimmed,
        };
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindChild<T>(child) is { } nested) return nested;
        }

        return null;
    }
}
