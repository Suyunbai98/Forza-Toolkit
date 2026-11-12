using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Livery;
using Microsoft.Win32;

namespace FH6Manager.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        Loaded += async (_, _) =>
        {
            await _viewModel.InitializeAsync(App.RootOverride);

            if (!string.IsNullOrWhiteSpace(App.BackupScreenshotPath) && _viewModel.SelectedProfile is not null)
            {
                await Task.Delay(300);
                var window = new BackupWindow(_viewModel.SelectedProfile) { Owner = this };
                window.Show();
                await Task.Delay(900);
                CaptureWindow(window, App.BackupScreenshotPath!);
                window.Close();
                Application.Current.Shutdown();
                return;
            }

            if (!string.IsNullOrWhiteSpace(App.ScreenshotPath))
                await CaptureAndExitAsync(App.ScreenshotPath!);
        };
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await _viewModel.RefreshAsync();
    }

    private void OnBackupClick(object sender, RoutedEventArgs e)
    {
        var profile = _viewModel.SelectedProfile;
        if (profile is null)
        {
            MessageBox.Show(this, "没有可用的存档配置。", "备份", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var window = new BackupWindow(profile) { Owner = this };
        window.ShowDialog();
        _ = _viewModel.RefreshAsync();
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
            Title = "导出涂装包",
            Filter = "FH6 涂装包 (*.fh6livery)|*.fh6livery",
            FileName = LiveryExport.SuggestFileName(card.Item),
            AddExtension = true,
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var result = LiveryExport.Export(card.Item, dialog.FileName);
            _viewModel.Status = $"已导出 {Path.GetFileName(result.FilePath)}（{result.Bytes / 1024.0:0.0} KB）";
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
        await Task.Delay(700);

        var dpi = VisualTreeHelper.GetDpi(this);
        var width = Math.Max(1, (int)(Root.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)(Root.ActualHeight * dpi.DpiScaleY));

        var bitmap = new RenderTargetBitmap(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(Root);

        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(full)) encoder.Save(stream);

        Console.WriteLine($"screenshot: {full}");
        Application.Current.Shutdown();
    }
}
