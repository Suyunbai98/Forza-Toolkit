using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using FH6Manager.App.Hud;
using FH6Manager.App.Services;
using FH6Manager.App.ViewModels;

namespace FH6Manager.App;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;
    private const double ExpandedSidebarWidth = 204;
    private static readonly Duration SidebarWidthDuration = new(TimeSpan.FromMilliseconds(200));
    private static readonly Duration SidebarFadeDuration = new(TimeSpan.FromMilliseconds(160));
    private static readonly Thickness SidebarExpandedBorder = new(0, 0, 1, 0);
    private static readonly CubicEase SidebarEase = CreateSidebarEase();

    private static CubicEase CreateSidebarEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private readonly MainViewModel _viewModel = new();
    private readonly IDialogService _dialogs = new DialogService();
    private readonly ILiveryWorkflow _livery;
    private bool _isTransferring;
    private CancellationTokenSource? _navigateCts;
    private bool _isNavigating;
    private int _sidebarAnimGeneration;
    private bool _contentRenderedHandled;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    public MainWindow()
    {
        InitializeComponent();

        if (App.NativeChromeOverride)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
        }

        DataContext = _viewModel;

        var currentVersionText = Core.Updates.AppVersion.GetCurrentVersion(typeof(MainWindow).Assembly).ToDisplayString();
        Title = $"FH6 工具箱 {currentVersionText}";
        VersionBadge.Text = currentVersionText;

        _livery = new LiveryWorkflow(_dialogs);

        ThemeManager.Changed += OnThemeChanged;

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
            else if (e.PropertyName == nameof(MainViewModel.IsSidebarCollapsed))
                UpdateSidebarVisual(animate: true);
            else if (e.PropertyName == nameof(MainViewModel.Selected) && _viewModel.Selected is { } sel)
                Livery3DService.Instance.SwitchIfOpen(sel);
        };

        Loaded += async (_, _) =>
        {
            StartupDiagnostics.Mark("MainWindow.Loaded");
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

        ContentRendered += (_, _) =>
        {
            if (_contentRenderedHandled) return;
            _contentRenderedHandled = true;

            _viewModel.Update.CleanupPreviousArtifactsAsync();

            if (!string.IsNullOrWhiteSpace(App.UpdatedToVersion))
            {
                _viewModel.Update.NotifyUpdatedTo(App.UpdatedToVersion!);
                _viewModel.Status = _viewModel.Update.StatusText;
            }

            if (!App.IsAutomationRun)
                _viewModel.Update.ScheduleStartupAutoCheck();
        };
    }

    internal string? GetInFlightOperationReason()
    {
        if (BackupPage.IsBusy) return "存档备份或恢复";
        if (_isTransferring) return "导入或导出涂装";
        if (_isNavigating) return "游戏内涂装定位";
        return null;
    }

    private void OnLiveryPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Controls.VirtualizingCenteredWrapPanel panel) return;
        panel.VisibleRangeChanged -= OnLiveryVisibleRangeChanged;
        panel.VisibleRangeChanged += OnLiveryVisibleRangeChanged;
        if (panel.FirstRealizedIndex >= 0 && panel.LastRealizedIndex >= panel.FirstRealizedIndex)
            _viewModel.RequestVisibleThumbnails(panel.FirstRealizedIndex, panel.LastRealizedIndex);
    }

    private void OnLiveryVisibleRangeChanged(int firstIndex, int lastIndex) =>
        _viewModel.RequestVisibleThumbnails(firstIndex, lastIndex);

    private void OnTuningPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Controls.VirtualizingCenteredWrapPanel panel) return;
        panel.VisibleRangeChanged -= OnTuningVisibleRangeChanged;
        panel.VisibleRangeChanged += OnTuningVisibleRangeChanged;
        if (panel.FirstRealizedIndex >= 0 && panel.LastRealizedIndex >= panel.FirstRealizedIndex)
            _viewModel.Tuning.RequestVisibleThumbnails(panel.FirstRealizedIndex, panel.LastRealizedIndex);
    }

    private void OnTuningVisibleRangeChanged(int firstIndex, int lastIndex) =>
        _viewModel.Tuning.RequestVisibleThumbnails(firstIndex, lastIndex);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        TryApplyDwmChrome();
    }

    private void OnThemeChanged() => TryApplyDwmDarkMode();

    private void TryApplyDwmChrome()
    {
        var cornerHr = 0;
        var darkHr = 0;
        var cornerApplied = false;
        var darkApplied = false;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // DWMWA_WINDOW_CORNER_PREFERENCE (33) 仅在 Windows 11 (Build >= 22000) 且非软渲染/原生边框兼容模式下调用。
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
                    System.Windows.Media.RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly &&
                    !App.NativeChromeOverride)
                {
                    var corner = DwmwcpRound;
                    cornerHr = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
                    cornerApplied = true;
                }

                (darkApplied, darkHr) = TryApplyDwmDarkMode(hwnd);
            }
        }
        catch
        {
            // Windows 10 或不支持 DWM 圆角的系统静默降级
        }

        StartupDiagnostics.Mark(
            "MainWindow.OnSourceInitialized",
            $"corner={(cornerApplied ? $"0x{cornerHr:X8}" : "skip")} dark={(darkApplied ? $"0x{darkHr:X8}" : "skip")}");
    }

    private (bool Applied, int HResult) TryApplyDwmDarkMode(IntPtr hwnd = default)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            return (false, 0);

        try
        {
            if (hwnd == IntPtr.Zero) hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return (false, 0);

            var dark = ThemeManager.Current.Equals(ThemeManager.Dark, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            return (true, DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)));
        }
        catch
        {
            // 静默降级
            return (false, 0);
        }
    }

    private void UpdateSidebarVisual(bool animate)
    {
        var collapsed = _viewModel.IsSidebarCollapsed;
        var gen = ++_sidebarAnimGeneration;

        SidebarToggleButton.ToolTip = collapsed ? "展开侧边栏" : "收起侧边栏";
        SidebarPanel.IsHitTestVisible = !collapsed;

        if (!animate)
        {
            SidebarPanel.BeginAnimation(WidthProperty, null);
            SidebarPanel.BeginAnimation(OpacityProperty, null);
            CollapsedBrand.BeginAnimation(OpacityProperty, null);

            SidebarPanel.Width = collapsed ? 0 : ExpandedSidebarWidth;
            SidebarPanel.Opacity = collapsed ? 0 : 1;
            SidebarPanel.BorderThickness = collapsed ? new Thickness(0) : SidebarExpandedBorder;
            SidebarPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;

            CollapsedBrand.Opacity = collapsed ? 1 : 0;
            CollapsedBrand.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (!collapsed)
        {
            SidebarPanel.BorderThickness = SidebarExpandedBorder;
            SidebarPanel.Visibility = Visibility.Visible;
        }

        var currentWidth = double.IsNaN(SidebarPanel.Width) ? SidebarPanel.ActualWidth : SidebarPanel.Width;
        var widthAnim = new DoubleAnimation
        {
            From = currentWidth,
            To = collapsed ? 0 : ExpandedSidebarWidth,
            Duration = SidebarWidthDuration,
            EasingFunction = SidebarEase,
        };
        if (collapsed)
        {
            widthAnim.Completed += (_, _) =>
            {
                if (_sidebarAnimGeneration == gen && _viewModel.IsSidebarCollapsed)
                {
                    SidebarPanel.BorderThickness = new Thickness(0);
                    SidebarPanel.Visibility = Visibility.Collapsed;
                }
            };
        }
        SidebarPanel.BeginAnimation(WidthProperty, widthAnim, HandoffBehavior.SnapshotAndReplace);

        var opacityAnim = new DoubleAnimation
        {
            From = SidebarPanel.Opacity,
            To = collapsed ? 0 : 1,
            Duration = SidebarFadeDuration,
            EasingFunction = SidebarEase,
        };
        SidebarPanel.BeginAnimation(OpacityProperty, opacityAnim, HandoffBehavior.SnapshotAndReplace);

        if (collapsed)
            CollapsedBrand.Visibility = Visibility.Visible;

        var currentBrandOpacity = CollapsedBrand.Visibility == Visibility.Visible ? CollapsedBrand.Opacity : 0.0;
        var brandAnim = new DoubleAnimation
        {
            From = currentBrandOpacity,
            To = collapsed ? 1 : 0,
            Duration = SidebarFadeDuration,
            EasingFunction = SidebarEase,
        };
        if (!collapsed)
        {
            brandAnim.Completed += (_, _) =>
            {
                if (_sidebarAnimGeneration == gen && !_viewModel.IsSidebarCollapsed)
                    CollapsedBrand.Visibility = Visibility.Collapsed;
            };
        }
        CollapsedBrand.BeginAnimation(OpacityProperty, brandAnim, HandoffBehavior.SnapshotAndReplace);
    }

    private void OnToggleSidebarClick(object sender, RoutedEventArgs e) =>
        _viewModel.IsSidebarCollapsed = !_viewModel.IsSidebarCollapsed;

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        _viewModel.SearchText = string.Empty;
        LiverySearchBox.Focus();
    }

    private void OnClearTuningSearchClick(object sender, RoutedEventArgs e)
    {
        _viewModel.Tuning.SearchText = string.Empty;
        TuningSearchBox.Focus();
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
        OpenFolderInExplorer(path);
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
        catch (Exception ex)
        {
            _viewModel.Status = "批量导出失败：" + ex.Message;
            _dialogs.Error(this, ex.Message, "批量导出失败");
        }
        finally
        {
            _isTransferring = false;
        }
    }

    private void OnLiveryCardDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (sender is not ListBoxItem { DataContext: LiveryCard card }) return;

        if (!ReferenceEquals(_viewModel.Selected, card))
            _viewModel.Selected = card;

        e.Handled = true;

        var action = SettingsStore.Current.LiveryDoubleClickAction;
        if (string.Equals(action, AppSettings.LiveryDoubleClickView3D, StringComparison.OrdinalIgnoreCase))
            OnView3DClick(sender, e);
        else
            OnViewLargeClick(sender, e);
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
        OpenFolderInExplorer(path);
    }

    private static void OpenFolderInExplorer(string path)
    {
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(path);
        using var _ = Process.Start(psi);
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
        catch (Exception ex)
        {
            _viewModel.Status = "导出失败：" + ex.Message;
            _dialogs.Error(this, ex.Message, "导出失败");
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

            var outcome = await Task.Run(() => InGameNavigator.NavigateAsync(
                profile.Location.ContainersRoot,
                card.Item.ContainerName,
                timing,
                progress,
                cts.Token));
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

    private void OnView3DClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is not { } card)
        {
            _dialogs.Info(this, "请先选择一件涂装。", "3D 预览");
            return;
        }

        var cLivery = Path.Combine(card.Item.DirectoryPath, "C_livery");
        if (!File.Exists(cLivery))
        {
            _dialogs.Warning(this, "该涂装缺少 C_livery 文件，无法进行 3D 预览。", "3D 预览");
            return;
        }

        Livery3DService.Instance.ShowOrSwitch(this, card);
    }

    protected override void OnClosed(EventArgs e)
    {
        ThemeManager.Changed -= OnThemeChanged;
        _navigateCts?.Cancel();
        Livery3DService.Instance.DisposeNow();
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

        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
    }
}
