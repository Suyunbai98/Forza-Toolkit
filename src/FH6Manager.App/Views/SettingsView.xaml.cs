using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using FH6Manager.App.Hud;
using FH6Manager.App.Services;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;

namespace FH6Manager.App.Views;

public partial class SettingsView : UserControl
{
    private bool _loadingTheme;
    private bool _loadingHud;
    private bool _loadingInGame;
    private bool _loadingUpdate;
    private int _statsGeneration;
    private UpdateCoordinator? _boundUpdate;

    private static readonly (int Hold, int Interval, int Wrap, int Turn, int Switch)[] InGamePresets =
    [
        (25, 40, 120, 70, 400),
        (35, 55, 180, 100, 500),
        (50, 80, 260, 140, 650),
    ];

    public SettingsView()
    {
        InitializeComponent();
        // 延迟至首次可见再刷新，避免启动期在隐藏态同步构造 HudService、Skia 渲染器与重复解析车表。
        Loaded += (_, _) => { if (IsVisible) Refresh(); };
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Refresh(); };
    }

    public void Refresh()
    {
        _loadingTheme = true;
        ThemeBox.SelectedIndex = ThemeManager.Current == ThemeManager.Light ? 1 : 0;
        CompactBadgesBox.IsChecked = SettingsStore.Current.CompactLiveryBadges;
        SoftwareRenderingBox.IsChecked = SettingsStore.Current.SoftwareRendering;
        LiveryDoubleClickBox.SelectedIndex = string.Equals(
            SettingsStore.Current.LiveryDoubleClickAction,
            AppSettings.LiveryDoubleClickView3D,
            StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _loadingTheme = false;

        _loadingUpdate = true;
        AutoCheckUpdatesBox.IsChecked = SettingsStore.Current.Update.AutoCheckUpdates;
        _loadingUpdate = false;

        VersionText.Text = Core.Updates.AppVersion.GetCurrentVersion(typeof(SettingsView).Assembly).ToDisplayString();

        RefreshHud();
        RefreshInGame();

        var vm = DataContext as MainViewModel;
        BindUpdateCoordinator(vm?.Update);
        if (vm is not null && vm.CarCatalogCount > 0)
            CarTableText.Text = $"{vm.CarCatalogCount} 条（在线表 + 本地表合并）";
        else
            CarTableText.Text = "读取中…";

        CacheText.Text = "统计中…";
        CachePathText.Text = ThumbnailCache.Root;

        BackupPathText.Text = BackupService.DefaultRoot;
        RefreshGameDirText();
        AppPathText.Text = AppContext.BaseDirectory;
        SettingsPathText.Text = SettingsStore.Path;
        SettingsErrorText.Text = SettingsStore.LastError ?? string.Empty;
        SettingsErrorText.Visibility = string.IsNullOrEmpty(SettingsStore.LastError)
            ? Visibility.Collapsed
            : Visibility.Visible;
        SavePathText.Text = vm?.SelectedProfile?.Location.ContainersRoot ?? "-";

        _ = RefreshAsyncStatsAsync(vm?.SelectedProfile?.Location.Game ?? Core.Save.GameTitle.FH6, vm?.CarCatalogCount ?? 0);
    }

    private async Task RefreshAsyncStatsAsync(Core.Save.GameTitle game, int knownCatalogCount)
    {
        var gen = Interlocked.Increment(ref _statsGeneration);
        try
        {
            var stats = await Task.Run(() =>
            {
                var catalogCount = knownCatalogCount > 0 ? knownCatalogCount : CarCatalog.LoadDefault(game).Count;
                var cache = ThumbnailCache.GetStats();
                return (catalogCount, cache.Files, cache.Bytes);
            });

            if (gen != _statsGeneration || !IsLoaded) return;
            CarTableText.Text = $"{stats.catalogCount} 条（在线表 + 本地表合并）";
            CacheText.Text = $"{stats.Files} 个文件 · {stats.Bytes / 1024.0 / 1024:0.0} MB";
        }
        catch (Exception)
        {
            // 异步统计异常不影响设置页显示
        }
    }

    private void RefreshHud()
    {
        _loadingHud = true;
        try
        {
            var s = HudService.Instance.Settings;
            HudIpBox.Text = s.ListenAddress;
            HudPortBox.Text = s.Port.ToString();
            HudFpsBox.SelectedIndex = s.Fps == 30 ? 1 : 0;
            HudPowerBox.SelectedIndex = s.PowerUnit.ToUpperInvariant() switch
            {
                "PS" => 1,
                "HP" => 2,
                _ => 0,
            };
            HudUnitsBox.SelectedIndex = s.Units.Equals("mph", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            ShowNotRacingBox.IsChecked = s.ShowWhenNotRacing;
            HudOpacitySlider.Value = s.Current.ClampedOpacity;
            HudToggleKeyBox.Text = s.ToggleHotkey;
            HudEditKeyBox.Text = s.EditHotkey;
            HudEditTriggerBox.SelectedIndex = s.EditModeTrigger.Equals("Toggle", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            HudGForceResetKeyBox.Text = s.GForceResetHotkey;
            HudThrottleEmaBox.Text = $"{s.ClampedThrottleEma:0.00}";
            HudRpmEmaBox.Text = $"{s.ClampedRpmEma:0.00}";
            HudGEmaBox.Text = $"{s.ClampedGForceEma:0.00}";
        }
        finally
        {
            _loadingHud = false;
        }
    }

    private void ApplyHud(bool debounced = false)
    {
        if (_loadingHud) return;
        if (HudIpBox is null || HudPortBox is null || HudFpsBox is null || HudPowerBox is null ||
            HudUnitsBox is null || ShowNotRacingBox is null || HudOpacitySlider is null ||
            HudToggleKeyBox is null || HudEditKeyBox is null || HudEditTriggerBox is null || HudGForceResetKeyBox is null ||
            HudThrottleEmaBox is null || HudRpmEmaBox is null || HudGEmaBox is null)
        {
            return;
        }

        var s = HudService.Instance.Settings;

        var ip = HudIpBox.Text.Trim();
        if (ip.Length > 0) s.ListenAddress = ip;

        if (int.TryParse(HudPortBox.Text, out var port) && port is > 0 and < 65536)
            s.Port = port;

        s.Fps = HudFpsBox.SelectedIndex == 1 ? 30 : 60;
        s.PowerUnit = HudPowerBox.SelectedIndex switch
        {
            1 => "PS",
            2 => "HP",
            _ => "kW",
        };
        s.Units = HudUnitsBox.SelectedIndex == 1 ? "mph" : "kmh";
        s.ShowWhenNotRacing = ShowNotRacingBox.IsChecked == true;
        s.Current.Opacity = HudOpacitySlider.Value;

        var toggle = HudToggleKeyBox.Text.Trim();
        if (toggle.Length > 0) s.ToggleHotkey = toggle;

        var edit = HudEditKeyBox.Text.Trim();
        if (edit.Length > 0) s.EditHotkey = edit;

        s.EditModeTrigger = HudEditTriggerBox.SelectedIndex == 1 ? "Toggle" : "Hold";

        s.ThrottleEma = ParseEma(HudThrottleEmaBox.Text, s.ThrottleEma);
        s.RpmEma = ParseEma(HudRpmEmaBox.Text, s.RpmEma);
        s.GForceEma = ParseEma(HudGEmaBox.Text, s.GForceEma);
        HudThrottleEmaBox.Text = $"{s.ClampedThrottleEma:0.00}";
        HudRpmEmaBox.Text = $"{s.ClampedRpmEma:0.00}";
        HudGEmaBox.Text = $"{s.ClampedGForceEma:0.00}";

        var reset = HudGForceResetKeyBox.Text.Trim();
        if (reset.Length > 0) s.GForceResetHotkey = reset;

        if (debounced) SettingsStore.SaveDebounced();
        else SettingsStore.Save();
        HudService.Instance.ApplySettings();
    }

    private void OnHudEmaBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyEmaBoxes();
    }

    private void OnHudEmaBoxLostFocus(object sender, RoutedEventArgs e) => ApplyEmaBoxes();

    private void ApplyEmaBoxes() => ApplyHud();

    private static double ParseEma(string text, double fallback)
    {
        return double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 0.0, 1.0)
            : Math.Clamp(fallback, 0.0, 1.0);
    }

    private void OnHudTextChanged(object sender, RoutedEventArgs e) => ApplyHud();
    private void OnHudSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyHud(debounced: true);
    private void OnHudSelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyHud();
    private void OnHudChecked(object sender, RoutedEventArgs e) => ApplyHud();

    private void RefreshInGame()
    {
        _loadingInGame = true;
        try
        {
            var s = SettingsStore.Current.InGame;
            InGameRowsBox.SelectedIndex = s.MyDesignsRows >= 3 ? 1 : 0;
            InGameOffsetBox.Text = s.ServerLiveriesOffset.ToString();
            InGameHoldBox.Text = s.NavKeyHoldMs.ToString();
            InGameIntervalBox.Text = s.NavKeyIntervalMs.ToString();
            InGameWrapBox.Text = s.NavWrapDelayMs.ToString();
            InGameTurnBox.Text = s.NavTurnDelayMs.ToString();
            InGameSwitchBox.Text = s.NavSwitchDelayMs.ToString();
            InGameParkCursorBox.IsChecked = s.NavParkCursor;

            var presetIndex = 3;
            for (var i = 0; i < InGamePresets.Length; i++)
            {
                if (InGamePresets[i] == (s.NavKeyHoldMs, s.NavKeyIntervalMs, s.NavWrapDelayMs, s.NavTurnDelayMs, s.NavSwitchDelayMs))
                    presetIndex = i;
            }
            InGameSpeedBox.SelectedIndex = presetIndex;
        }
        finally
        {
            _loadingInGame = false;
        }
    }

    private void ApplyInGame(bool updateSpeedBox = false)
    {
        if (_loadingInGame) return;
        if (InGameRowsBox is null || InGameOffsetBox is null || InGameHoldBox is null || InGameIntervalBox is null ||
            InGameWrapBox is null || InGameTurnBox is null || InGameSwitchBox is null || InGameParkCursorBox is null ||
            InGameSpeedBox is null)
        {
            return;
        }

        var s = SettingsStore.Current.InGame;
        s.MyDesignsRows = InGameRowsBox.SelectedIndex == 1 ? 3 : 2;
        s.ServerLiveriesOffset = ParseClamped(InGameOffsetBox.Text, s.ServerLiveriesOffset, 0, 50);
        s.NavKeyHoldMs = ParseClamped(InGameHoldBox.Text, s.NavKeyHoldMs, 10, 500);
        s.NavKeyIntervalMs = ParseClamped(InGameIntervalBox.Text, s.NavKeyIntervalMs, 15, 2000);
        s.NavWrapDelayMs = ParseClamped(InGameWrapBox.Text, s.NavWrapDelayMs, 0, 2000);
        s.NavTurnDelayMs = ParseClamped(InGameTurnBox.Text, s.NavTurnDelayMs, 0, 2000);
        s.NavSwitchDelayMs = ParseClamped(InGameSwitchBox.Text, s.NavSwitchDelayMs, 50, 5000);
        s.NavParkCursor = InGameParkCursorBox.IsChecked == true;

        InGameOffsetBox.Text = s.ServerLiveriesOffset.ToString();
        InGameHoldBox.Text = s.NavKeyHoldMs.ToString();
        InGameIntervalBox.Text = s.NavKeyIntervalMs.ToString();
        InGameWrapBox.Text = s.NavWrapDelayMs.ToString();
        InGameTurnBox.Text = s.NavTurnDelayMs.ToString();
        InGameSwitchBox.Text = s.NavSwitchDelayMs.ToString();

        SettingsStore.Save();
        (DataContext as MainViewModel)?.ApplyInGameLayout();

        if (updateSpeedBox)
        {
            var presetIndex = 3;
            for (var i = 0; i < InGamePresets.Length; i++)
            {
                if (InGamePresets[i] == (s.NavKeyHoldMs, s.NavKeyIntervalMs, s.NavWrapDelayMs, s.NavTurnDelayMs, s.NavSwitchDelayMs))
                    presetIndex = i;
            }

            _loadingInGame = true;
            InGameSpeedBox.SelectedIndex = presetIndex;
            _loadingInGame = false;
        }
    }

    private static int ParseClamped(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), out var value) ? Math.Clamp(value, min, max) : Math.Clamp(fallback, min, max);

    private void OnInGameSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingInGame) return;
        if (ReferenceEquals(sender, InGameSpeedBox))
        {
            var index = InGameSpeedBox.SelectedIndex;
            if (index >= 0 && index < InGamePresets.Length)
            {
                var preset = InGamePresets[index];
                InGameHoldBox.Text = preset.Hold.ToString();
                InGameIntervalBox.Text = preset.Interval.ToString();
                InGameWrapBox.Text = preset.Wrap.ToString();
                InGameTurnBox.Text = preset.Turn.ToString();
                InGameSwitchBox.Text = preset.Switch.ToString();
                ApplyInGame();
            }
            return;
        }

        ApplyInGame();
    }

    private void OnInGameTextChanged(object sender, RoutedEventArgs e) => ApplyInGame(updateSpeedBox: true);

    private void OnInGameKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyInGame(updateSpeedBox: true);
    }

    private void OnInGameChecked(object sender, RoutedEventArgs e) => ApplyInGame();

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTheme || ThemeBox.SelectedItem is not ComboBoxItem item) return;
        var theme = item.Tag as string ?? ThemeManager.Dark;
        ThemeManager.Apply(theme);
    }

    private void OnCompactBadgesChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingTheme || CompactBadgesBox is null) return;
        var compact = CompactBadgesBox.IsChecked == true;
        SettingsStore.Current.CompactLiveryBadges = compact;
        SettingsStore.Save();
        if (DataContext is MainViewModel vm)
            vm.CompactLiveryBadges = compact;
    }

    private void OnSoftwareRenderingChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingTheme || SoftwareRenderingBox is null) return;
        SettingsStore.Current.SoftwareRendering = SoftwareRenderingBox.IsChecked == true;
        SettingsStore.Save();
    }

    private void OnLiveryDoubleClickChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTheme || LiveryDoubleClickBox?.SelectedItem is not ComboBoxItem item) return;
        var action = AppSettings.NormalizeLiveryDoubleClickAction(item.Tag as string);
        if (string.Equals(SettingsStore.Current.LiveryDoubleClickAction, action, StringComparison.Ordinal))
            return;
        SettingsStore.Current.LiveryDoubleClickAction = action;
        SettingsStore.Save();
    }

    private async void OnUpdateCarsClick(object sender, RoutedEventArgs e)
    {
        UpdateCarsButton.IsEnabled = false;
        try
        {
            var workflow = new CarTableWorkflow(new DialogService());
            await workflow.UpdateAsync(Window.GetWindow(this)!, async () =>
            {
                if (DataContext is MainViewModel vm) await vm.ReloadAfterCatalogUpdateAsync();
                Refresh();
            });
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel vm) vm.Status = "更新车表失败：" + ex.Message;
            new DialogService().Error(Window.GetWindow(this)!, ex.Message, "更新车表失败");
        }
        finally
        {
            UpdateCarsButton.IsEnabled = true;
        }
    }

    private void OnOpenCacheClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ThumbnailCache.Root);
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(ThumbnailCache.Root);
        using var _ = Process.Start(psi);
    }

    private async void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        var btn = sender as Button;
        if (btn is not null) btn.IsEnabled = false;
        try
        {
            await ThumbnailCacheWriter.ClearAsync();
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLogger.TryLog("SettingsView.OnClearCacheClick", ex);
        }
        finally
        {
            if (btn is not null) btn.IsEnabled = true;
        }
    }

    private void RefreshGameDirText()
    {
        var configured = SettingsStore.Current.GameInstallDirectory;
        GameDirText.Text = string.IsNullOrWhiteSpace(configured)
            ? "自动探测（首次打开 3D 预览时执行）"
            : configured;
    }

    private void OnPickGameDirClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 Forza Horizon 6 安装根目录（含 media\\Cars）",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

        var info = FH6Manager.Render.Discovery.GameInstallLocator.InspectCandidate(dlg.FolderName, "explicit");
        if (info is null)
        {
            new DialogService().Warning(Window.GetWindow(this)!, "该目录下未找到有效的 FH6 media\\Cars 车模目录（已排除 FH4/FH5）。", "游戏目录 (3D)");
            return;
        }

        SettingsStore.Current.GameInstallDirectory = info.InstallRoot;
        SettingsStore.Save();
        RefreshGameDirText();
        if (!info.IsReadable)
            new DialogService().Warning(Window.GetWindow(this)!, info.ReadabilityNote ?? "目录不可读。", "游戏目录 (3D)");
    }

    private void OnAutoDetectGameDirClick(object sender, RoutedEventArgs e)
    {
        SettingsStore.Current.GameInstallDirectory = null;
        SettingsStore.Save();
        var info = FH6Manager.Render.Discovery.GameInstallLocator.Locate();
        GameDirText.Text = info is null
            ? "未探测到 FH6 安装目录"
            : info.IsReadable ? info.InstallRoot : $"{info.InstallRoot}（{info.ReadabilityNote}）";
    }

    private void OnOpenBackupClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(BackupService.DefaultRoot);
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(BackupService.DefaultRoot);
        using var _ = Process.Start(psi);
    }

    private void OnOpenRepoClick(object sender, RoutedEventArgs e)
    {
        using var _ = Process.Start(new ProcessStartInfo("https://www.forzacardb.top")
        {
            UseShellExecute = true,
        });
    }

    private void BindUpdateCoordinator(UpdateCoordinator? coordinator)
    {
        if (!ReferenceEquals(_boundUpdate, coordinator))
        {
            if (_boundUpdate is not null)
                _boundUpdate.PropertyChanged -= OnUpdateCoordinatorChanged;
            _boundUpdate = coordinator;
            if (_boundUpdate is not null)
                _boundUpdate.PropertyChanged += OnUpdateCoordinatorChanged;
        }

        RefreshUpdateUi();
    }

    private void OnUpdateCoordinatorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshUpdateUi);
            return;
        }

        RefreshUpdateUi();
    }

    private void RefreshUpdateUi()
    {
        var u = _boundUpdate;
        if (u is null)
        {
            UpdatePanel.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = string.Empty;
            return;
        }

        UpdateStatusText.Text = u.StatusText;
        CheckUpdateButton.IsEnabled = u.CanCheckNow;
        CheckUpdateButton.Content = u.IsChecking ? "检查中…" : "检查更新";

        UpdatePanel.Visibility = u.IsPanelVisible ? Visibility.Visible : Visibility.Collapsed;
        UpdateNewVersionText.Text = string.IsNullOrEmpty(u.AvailableVersionText)
            ? "软件更新"
            : $"新版本 {u.AvailableVersionText}";
        UpdateSourceBadge.Visibility = string.IsNullOrEmpty(u.SourceBadge) ? Visibility.Collapsed : Visibility.Visible;
        UpdateSourceBadgeText.Text = u.SourceBadge;
        UpdateNotesText.Text = u.ReleaseNotes;
        UpdateNotesScroller.Visibility = string.IsNullOrEmpty(u.ReleaseNotes) ? Visibility.Collapsed : Visibility.Visible;

        var showProgress = u.Phase is UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart;
        UpdateProgressPanel.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.Value = u.DownloadPercent;
        UpdateDownloadDetailText.Text = u.DownloadDetail;

        var showError = u.Phase is UpdateUiPhase.Error or UpdateUiPhase.ManualDownloadRequired && !string.IsNullOrWhiteSpace(u.DownloadDetail);
        UpdateErrorDetailText.Visibility = showError ? Visibility.Visible : Visibility.Collapsed;
        UpdateErrorDetailText.Text = showError ? u.DownloadDetail : string.Empty;

        DownloadUpdateButton.Visibility = u.CanDownload ? Visibility.Visible : Visibility.Collapsed;
        SkipUpdateButton.Visibility = u.CanSkip ? Visibility.Visible : Visibility.Collapsed;
        CancelUpdateButton.Visibility = u.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
        RestartUpdateButton.Visibility = u.CanRestartApply ? Visibility.Visible : Visibility.Collapsed;
        ManualDownloadButton.Visibility =
            u.CanManualDownload && u.Phase is UpdateUiPhase.ManualDownloadRequired or UpdateUiPhase.Error
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void OnAutoCheckUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingUpdate || AutoCheckUpdatesBox is null) return;
        SettingsStore.Current.Update.AutoCheckUpdates = AutoCheckUpdatesBox.IsChecked == true;
        SettingsStore.Save();
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is not MainViewModel vm) return;
            BindUpdateCoordinator(vm.Update);
            await vm.Update.CheckForUpdatesAsync(manual: true);
        }
        catch (Exception ex)
        {
            CrashLogger.TryLog("SettingsView.OnCheckUpdateClick", ex);
        }
    }

    private async void OnDownloadUpdateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_boundUpdate is null) return;
            await _boundUpdate.DownloadUpdateAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.TryLog("SettingsView.OnDownloadUpdateClick", ex);
        }
    }

    private void OnSkipUpdateClick(object sender, RoutedEventArgs e) =>
        _boundUpdate?.SkipCurrentUpdate();

    private void OnCancelUpdateClick(object sender, RoutedEventArgs e) =>
        _boundUpdate?.CancelDownload();

    private void OnRestartUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_boundUpdate is null) return;
        var mainWindow = Window.GetWindow(this) as MainWindow;
        if (!_boundUpdate.TryRestartAndApplyUpdate(() => mainWindow?.GetInFlightOperationReason(), out var error) &&
            !string.IsNullOrWhiteSpace(error))
        {
            new DialogService().Warning(Window.GetWindow(this)!, error, "重启并更新");
        }
    }

    private void OnManualDownloadClick(object sender, RoutedEventArgs e) =>
        _boundUpdate?.OpenManualDownload();
}
