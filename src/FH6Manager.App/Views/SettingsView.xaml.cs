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
    private int _statsGeneration;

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
        _loadingTheme = false;

        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0";
        info = info.Split('+')[0].TrimStart('V', 'v');
        VersionText.Text = "V" + info;

        RefreshHud();
        RefreshInGame();

        var vm = DataContext as MainViewModel;
        if (vm is not null && vm.CarCatalogCount > 0)
            CarTableText.Text = $"{vm.CarCatalogCount} 条（在线表 + 本地表合并）";
        else
            CarTableText.Text = "读取中…";

        CacheText.Text = "统计中…";
        CachePathText.Text = ThumbnailCache.Root;

        BackupPathText.Text = BackupService.DefaultRoot;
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
        finally
        {
            UpdateCarsButton.IsEnabled = true;
        }
    }

    private void OnOpenCacheClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ThumbnailCache.Root);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ThumbnailCache.Root}\"") { UseShellExecute = true });
    }

    private void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        ThumbnailCache.Clear();
        Refresh();
    }

    private void OnOpenBackupClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(BackupService.DefaultRoot);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BackupService.DefaultRoot}\"") { UseShellExecute = true });
    }

    private void OnOpenRepoClick(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo("https://www.forzacardb.top")
        {
            UseShellExecute = true,
        });
    }
}
