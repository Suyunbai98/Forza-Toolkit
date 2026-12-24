using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FH6Manager.App.Hud;
using FH6Manager.App.Services;
using FH6Manager.App.ViewModels;

namespace FH6Manager.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private readonly IDialogService _dialogs = new DialogService();
    private readonly ILiveryWorkflow _livery;
    private readonly CarTableWorkflow _carTable;
    private bool _isTransferring;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        _livery = new LiveryWorkflow(_dialogs);
        _carTable = new CarTableWorkflow(_dialogs);

        SettingsStore.SaveFailed += message =>
        {
            _viewModel.Status = "设置保存失败：" + message;
            if (_viewModel.IsSettingsPage) SettingsPage.Refresh();
        };

        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentPage)) SyncPage();
            else if (e.PropertyName == nameof(MainViewModel.SelectedProfile) && _viewModel.IsBackupPage)
                BackupPage.SetProfile(_viewModel.SelectedProfile);
        };

        Loaded += async (_, _) =>
            await new StartupCoordinator(this, ShellRoot, _viewModel).RunAsync();
    }

    private void SyncPage()
    {
        if (_viewModel.IsBackupPage) BackupPage.SetProfile(_viewModel.SelectedProfile);
        else if (_viewModel.IsSettingsPage) SettingsPage.Refresh();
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
        if (sender is Button button) button.IsEnabled = false;

        try
        {
            await _carTable.UpdateAsync(this, _viewModel.ReloadAfterCatalogUpdateAsync);
        }
        finally
        {
            if (sender is Button b) b.IsEnabled = true;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await _viewModel.RefreshAsync();

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (_isTransferring) return;
        _isTransferring = true;
        try
        {
            if (_viewModel.SelectedProfile is not { } profile)
            {
                _dialogs.Info(this, "没有可用的存档配置。", "导入");
                return;
            }

            var report = await _livery.ImportAsync(this, profile);
            if (report is null) return;

            _viewModel.Status = $"导入完成：成功 {report.Succeeded} / {report.Total}";
            await _viewModel.RefreshAsync();
        }
        finally
        {
            _isTransferring = false;
        }
    }

    private async void OnBatchExportClick(object sender, RoutedEventArgs e)
    {
        if (_isTransferring) return;
        _isTransferring = true;
        try
        {
            var selected = Cards.SelectedItems.OfType<LiveryCard>().Select(c => c.Item).ToList();
            if (selected.Count == 0 && _viewModel.Selected?.Item is { } single)
                selected.Add(single);

            var status = await _livery.ExportManyAsync(this, selected);
            if (status is not null) _viewModel.Status = status;
        }
        finally
        {
            _isTransferring = false;
        }
    }

    private void OnViewLargeClick(object sender, RoutedEventArgs e)
    {
        var card = _viewModel.Selected;
        if (card?.Item.ThumbnailPath is null)
        {
            _dialogs.Info(this, "这个涂装没有可用的预览图。", "查看大图");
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

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_isTransferring) return;
        _isTransferring = true;
        try
        {
            if (_viewModel.Selected is not { } card) return;

            var status = await _livery.ExportOneAsync(this, card.Item);
            if (status is not null) _viewModel.Status = status;
        }
        finally
        {
            _isTransferring = false;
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
}
