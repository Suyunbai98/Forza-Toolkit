using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.App.Hud;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using Microsoft.Win32;

namespace FH6Manager.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage)) SyncPage();
            else if (e.PropertyName == nameof(MainViewModel.SelectedProfile) && _viewModel.IsBackupPage)
                BackupPage.SetProfile(_viewModel.SelectedProfile);
        };

        Loaded += async (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(App.PresetOverride))
            {
                Services.SettingsStore.Current.Hud.PresetId = App.PresetOverride!;
                Services.SettingsStore.Save();
            }

            await _viewModel.InitializeAsync(App.RootOverride);
            if (App.StartInTuningMode) await _viewModel.SwitchModeAsync(false);

            if (!string.IsNullOrWhiteSpace(App.PageOverride))
                await _viewModel.NavigateToAsync(App.PageOverride!);

            if (!string.IsNullOrWhiteSpace(App.BackdropTestPath))
            {
                HudService.Instance.TogglePreview();
                Services.SettingsStore.Current.Hud.PresetId = "f1-classic";
                HudService.Instance.Settings.Current.BackdropOpacity = 0.0;
                HudService.Instance.ApplySettings();
                await Task.Delay(800);
                if (HudService.Instance.Window is { } windowA)
                    CaptureWindow(windowA, App.BackdropTestPath!.Replace(".png", "-a.png"));
                HudService.Instance.Settings.Current.BackdropOpacity = 1.0;
                HudService.Instance.ApplySettings();
                await Task.Delay(500);
                if (HudService.Instance.Window is { } windowB)
                    CaptureWindow(windowB, App.BackdropTestPath!.Replace(".png", "-b.png"));
                HudService.Instance.Stop();
                Application.Current.Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(App.PreviewScreenshotPath))
            {
                HudService.Instance.TogglePreview();
                await Task.Delay(1500);
                if (HudService.Instance.Window is { } previewWindow)
                    CaptureWindow(previewWindow, App.PreviewScreenshotPath!);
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
                    CaptureWindow(suspensionWindow, App.HudSuspensionScreenshotPath!);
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
                    CaptureWindow(tireWindow, App.HudTireScreenshotPath!);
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
                    CaptureWindow(gWindow, App.HudGForceScreenshotPath!);
                HudService.Instance.Stop();
                Application.Current.Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(App.HudScreenshotPath))
            {
                HudService.Instance.Start();
                await Task.Delay(1500);
                if (HudService.Instance.Window is { } hudWindow)
                    CaptureWindow(hudWindow, App.HudScreenshotPath!);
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

            if (App.ZoomOverride is { } zoomOverride)
            {
                _viewModel.ZoomPercent = zoomOverride;
                _viewModel.Tuning.ZoomPercent = zoomOverride;
            }

            if (App.SortIndex is { } sortIndex)
            {
                if (_viewModel.IsLiveryMode && sortIndex < _viewModel.SortOptions.Count)
                    _viewModel.SelectedSort = _viewModel.SortOptions[sortIndex];
                else if (sortIndex < _viewModel.Tuning.SortOptions.Count)
                    _viewModel.Tuning.SelectedSort = _viewModel.Tuning.SortOptions[sortIndex];
            }

            if (App.FilterCarId is { } filterCar)
            {
                if (_viewModel.IsLiveryMode)
                    _viewModel.SelectedCarFilter = _viewModel.CarFilters.FirstOrDefault(f => f.CarId == filterCar);
                else
                    _viewModel.Tuning.SelectedCarFilter = _viewModel.Tuning.CarFilters.FirstOrDefault(f => f.CarId == filterCar);
            }

            if (!string.IsNullOrWhiteSpace(App.ImportZipPath) && !string.IsNullOrWhiteSpace(App.ImportScreenshotPath))
            {
                await ShowImportScreenshotAsync(App.ImportZipPath!, App.ImportScreenshotPath!);
                return;
            }

            if (!string.IsNullOrWhiteSpace(App.BackupScreenshotPath))
            {
                await _viewModel.NavigateToAsync("backup");
                await Task.Delay(500);
                CaptureWindow(this, App.BackupScreenshotPath!);
                Application.Current.Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(App.ViewerScreenshotPath) && _viewModel.Selected?.Item.ThumbnailPath is { } viewerPath)
            {
                var viewer = new ImageViewerWindow(viewerPath, _viewModel.Selected.Item.DisplayTitle) { Owner = this };
                viewer.Show();
                await Task.Delay(900);
                CaptureWindow(viewer, App.ViewerScreenshotPath!);
                viewer.Close();
                Application.Current.Shutdown();
                return;
            }

            if (App.ScrollToBottom)
            {
                if (FindChild<Views.TelemetryView>(this) is { } tv && FindChild<ScrollViewer>(tv) is { } sv)
                    sv.ScrollToEnd();
                await Task.Delay(400);
            }

            if (!string.IsNullOrWhiteSpace(App.ScreenshotPath))
                await CaptureAndExitAsync(App.ScreenshotPath!);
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

    private async Task ShowImportScreenshotAsync(string zip, string png)
    {
        var catalog = CarCatalog.LoadDefault();
        var read = LiveryArchive.Read(zip, catalog);
        var window = new ImportPreviewWindow(read.Packages, read.Errors, catalog) { Owner = this };
        window.Show();
        await Task.Delay(900);
        CaptureWindow(window, png);
        window.Close();
        Application.Current.Shutdown();
    }

    private void OnTuningOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var path = _viewModel.Tuning.Selected?.DirectoryPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private void OnTuningCopyNameClick(object sender, RoutedEventArgs e)
    {
        var name = _viewModel.Tuning.Selected?.ContainerName;
        if (!string.IsNullOrWhiteSpace(name)) Clipboard.SetText(name);
    }

    private async void OnUpdateCarsClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button) button.IsEnabled = false;

        try
        {
            var result = await CarTableUpdater.UpdateAsync();
            if (!result.Ok)
            {
                MessageBox.Show(this, "更新失败：" + result.Error, "更新车型表", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await _viewModel.ReloadAfterCatalogUpdateAsync();
            MessageBox.Show(this, $"车型表已更新：{result.Entries} 条\n{result.Path}", "更新车型表",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "更新车型表", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            if (sender is System.Windows.Controls.Button b) b.IsEnabled = true;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshAsync();
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var profile = _viewModel.SelectedProfile;
        if (profile is null)
        {
            MessageBox.Show(this, "没有可用的存档配置。", "导入", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择涂装压缩包",
            Filter = "涂装压缩包 (*.zip;*.7z;*.rar;*.tar)|*.zip;*.7z;*.rar;*.tar|所有文件 (*.*)|*.*",
            Multiselect = true,
        };

        if (dialog.ShowDialog(this) != true) return;

        var catalog = CarCatalog.LoadDefault();
        var packages = new List<LiveryPackage>();
        var errors = new List<string>();

        foreach (var file in dialog.FileNames)
        {
            var read = LiveryArchive.Read(file, catalog);
            packages.AddRange(read.Packages);
            errors.AddRange(read.Errors);
        }

        if (packages.Count == 0)
        {
            var detail = errors.Count > 0 ? "\n\n" + string.Join("\n", errors.Take(6)) : string.Empty;
            MessageBox.Show(this, "未读取到涂装。" + detail, "导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var preview = new ImportPreviewWindow(packages, errors, catalog) { Owner = this };
        if (preview.ShowDialog() != true) return;

        if (SaveLocator.IsGameRunning())
        {
            MessageBox.Show(this, "游戏正在运行，请先退出游戏再导入。", "导入", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var ok = 0;
        var failed = new List<string>();

        foreach (var item in preview.Items)
        {
            try
            {
                LiveryArchive.Import(item.Package, profile.Location);
                ok++;
            }
            catch (Exception ex)
            {
                failed.Add($"{item.Package.FolderName}: {ex.Message}");
            }
        }

        var message = $"导入完成：成功 {ok} 个";
        if (failed.Count > 0) message += $"，失败 {failed.Count} 个\n\n{string.Join("\n", failed.Take(6))}";
        if (errors.Count > 0) message += $"\n\n另有 {errors.Count} 个文件读取失败。";

        MessageBox.Show(this, message, "导入", MessageBoxButton.OK, MessageBoxImage.Information);
        _viewModel.Status = $"导入完成：成功 {ok} / {packages.Count}";
        await _viewModel.RefreshAsync();
    }

    private void OnBatchExportClick(object sender, RoutedEventArgs e)
    {
        var selected = Cards.SelectedItems.OfType<LiveryCard>().Select(c => c.Item).ToList();
        if (selected.Count == 0)
        {
            var single = _viewModel.Selected?.Item;
            if (single is null)
            {
                MessageBox.Show(this, "请先在列表中选择要导出的涂装（可按住 Ctrl / Shift 多选）。",
                    "批量导出", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            selected.Add(single);
        }

        var folder = new OpenFolderDialog { Title = "选择导出目录" };
        if (folder.ShowDialog(this) != true) return;

        try
        {
            var written = LiveryArchive.ExportMany(selected, folder.FolderName);
            _viewModel.Status = $"已导出 {written.Count} 个涂装 → {folder.FolderName}";
            MessageBox.Show(this, $"导出完成：{written.Count} 个压缩包\n{folder.FolderName}",
                "批量导出", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnViewLargeClick(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.Selected;
        if (card?.Item.ThumbnailPath is null)
        {
            MessageBox.Show(this, "这个涂装没有可用的预览图。", "查看大图", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new ImageViewerWindow(card.Item.ThumbnailPath!, card.Item.DisplayTitle) { Owner = this };
        window.ShowDialog();
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var path = _viewModel.Selected?.DirectoryPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.Selected;
        if (card is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "导出涂装压缩包",
            Filter = "涂装压缩包 (*.zip)|*.zip",
            FileName = LiveryArchive.SuggestFileName(card.Item),
            AddExtension = true,
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var path = LiveryArchive.Export(card.Item, dialog.FileName);
            var size = new FileInfo(path).Length;
            _viewModel.Status = $"已导出 {Path.GetFileName(path)}（{size / 1024.0:0.0} KB）";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnCopyNameClick(object sender, RoutedEventArgs e)
    {
        var name = _viewModel.Selected?.ContainerName;
        if (!string.IsNullOrWhiteSpace(name)) Clipboard.SetText(name);
    }

    protected override void OnClosed(EventArgs e)
    {
        HudService.Instance.Stop();
        base.OnClosed(e);
    }

    private void SyncPage()
    {
        if (_viewModel.IsBackupPage) BackupPage.SetProfile(_viewModel.SelectedProfile);
        else if (_viewModel.IsSettingsPage) SettingsPage.Refresh();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (MaximizeButton is null) return;

        var maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
    }

    private static void CaptureWindow(Window window, string path)
    {
        var visual = window.Content as FrameworkElement ?? window;
        var dpi = VisualTreeHelper.GetDpi(window);
        var width = Math.Max(1, (int)(visual.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)(visual.ActualHeight * dpi.DpiScaleY));
        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = File.Create(Path.GetFullPath(path));
        encoder.Save(stream);
    }

    private async Task CaptureAndExitAsync(string path)
    {
        await Task.Delay(1800);

        var dpi = VisualTreeHelper.GetDpi(this);
        var visual = ShellRoot;
        var width = Math.Max(1, (int)(visual.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)(visual.ActualHeight * dpi.DpiScaleY));

        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(full)) encoder.Save(stream);

        Console.WriteLine($"screenshot: {full}");
        Application.Current.Shutdown();
    }
}
