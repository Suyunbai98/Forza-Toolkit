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
    private bool _isTransferring;
    private CancellationTokenSource? _navigateCts;
    private bool _isNavigating;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;

        _livery = new LiveryWorkflow(_dialogs);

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
        {
            try
            {
                await new StartupCoordinator(this, ShellRoot, _viewModel).RunAsync();
            }
            catch (Exception ex)
            {
                _viewModel.Status = "启动初始化失败：" + ex.Message;
                _dialogs.Error(this, ex.Message, "启动失败");
            }
        };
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

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.RefreshAsync();
        }
        catch (Exception ex)
        {
            _viewModel.Status = "刷新失败：" + ex.Message;
            _dialogs.Error(this, ex.Message, "刷新失败");
        }
    }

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
        catch (Exception ex)
        {
            _viewModel.Status = "导入失败：" + ex.Message;
            _dialogs.Error(this, ex.Message, "导入失败");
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

    private async void OnNavigateToGameClick(object sender, RoutedEventArgs e)
    {
        if (_navigateCts is not null)
        {
            _navigateCts.Cancel(); // 发送期间按钮为「取消定位」
            return;
        }

        if (_isNavigating) return;
        if (_viewModel.Selected is not { } card || _viewModel.SelectedProfile is not { } profile) return;
        if (profile.Location.Game == Core.Save.GameTitle.FH5)
        {
            _dialogs.Info(this, "游戏内一键定位功能仅面向 Forza Horizon 6（FH6）存档。", "定位到游戏");
            return;
        }
        if (!card.HasGamePosition)
        {
            _dialogs.Info(this, "当前涂装缺少游戏内位置信息，请刷新涂装库后重试。", "定位到游戏");
            return;
        }

        _isNavigating = true;
        var cts = new CancellationTokenSource();
        _navigateCts = cts;
        NavigateButton.Content = "取消定位";

        try
        {
            var timing = SettingsStore.Current.InGame.Snapshot();
            var navigationFinished = false;
            var progress = new Progress<NavigationProgress>(p =>
            {
                if (!navigationFinished && !cts.IsCancellationRequested)
                    _viewModel.Status = $"正在定位 {p.PositionLabel}（{p.Sent} / {p.Total}）…";
            });

            var outcome = await InGameNavigator.NavigateAsync(
                profile.Location.ContainersRoot,
                card.Item.ContainerName,
                timing,
                progress,
                cts.Token);
            navigationFinished = true;

            var (message, isFailure) = DescribeNavigationOutcome(outcome, card.GamePositionText);
            _viewModel.Status = message;
            if (isFailure) _dialogs.Warning(this, message, "定位到游戏");
        }
        catch (Exception ex)
        {
            _viewModel.Status = "定位失败：" + ex.Message;
            _dialogs.Error(this, ex.Message, "定位到游戏");
        }
        finally
        {
            _isNavigating = false;
            if (ReferenceEquals(_navigateCts, cts)) _navigateCts = null;
            cts.Dispose();
            NavigateButton.Content = "定位到游戏";
        }
    }

    private static (string Message, bool IsFailure) DescribeNavigationOutcome(NavigationOutcome outcome, string position) => outcome switch
    {
        NavigationOutcome.Completed => ($"定位完成：已发送最短方向键序列到 {position}。", false),
        NavigationOutcome.AlreadyAtOrigin => ("已在 1行1列，无需按键。", false),
        NavigationOutcome.GameNotFound => ("未检测到运行中的 Forza Horizon 6 游戏窗口，请先启动游戏并打开「我的设计」。", true),
        NavigationOutcome.GameElevated => ("游戏以管理员权限运行，而工具箱为普通权限；请以管理员身份重新启动工具箱后再试。", true),
        NavigationOutcome.ActivationFailed => ("无法切换到游戏窗口，请手动点击一下游戏窗口后重试。", true),
        NavigationOutcome.FocusLost => ("发送途中游戏失去焦点，已安全中止。", true),
        NavigationOutcome.MouseMoved => ("检测到鼠标移动，已安全中止。可关闭「发键前停靠鼠标」后重试。", true),
        NavigationOutcome.CancelledByUser => ("已取消定位。", false),
        NavigationOutcome.LiveryNotInSave => ("实时重扫发现该涂装已不在当前存档目录中，请刷新涂装库后重试。", true),
        _ => ("定位未完成。", true),
    };

    protected override void OnClosed(EventArgs e)
    {
        _navigateCts?.Cancel();
        _viewModel.Dispose();
        HudService.Instance.Stop();
        base.OnClosed(e);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        if (ShellRoot is not null)
            ShellRoot.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);

        if (MaximizeButton is null) return;

        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
    }
}
