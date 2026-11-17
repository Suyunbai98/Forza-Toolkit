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

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Refresh(); };
    }

    public void Refresh()
    {
        _loadingTheme = true;
        ThemeBox.SelectedIndex = ThemeManager.Current == ThemeManager.Light ? 1 : 0;
        _loadingTheme = false;

        var info = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0";
        info = info.Split('+')[0].TrimStart('V', 'v');
        VersionText.Text = "V" + info;

        RefreshHud();

        var catalog = CarCatalog.LoadDefault((DataContext as MainViewModel)?.SelectedProfile?.Location.Game ?? Core.Save.GameTitle.FH6);
        CarTableText.Text = $"{catalog.Count} 条（在线表 + 本地表合并）";

        var (files, bytes) = ThumbnailCache.GetStats();
        CacheText.Text = $"{files} 个文件 · {bytes / 1024.0 / 1024:0.0} MB";
        CachePathText.Text = ThumbnailCache.Root;

        BackupPathText.Text = BackupService.DefaultRoot;
        AppPathText.Text = AppContext.BaseDirectory;
        SavePathText.Text = (DataContext as MainViewModel)?.SelectedProfile?.Location.ContainersRoot ?? "-";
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
            HudThrottleEmaSlider.Value = s.ClampedThrottleEma;
            HudThrottleEmaBox.Text = $"{s.ClampedThrottleEma:0.00}";
            HudRpmEmaSlider.Value = s.ClampedRpmEma;
            HudRpmEmaBox.Text = $"{s.ClampedRpmEma:0.00}";
            HudGEmaSlider.Value = s.ClampedGForceEma;
            HudGEmaBox.Text = $"{s.ClampedGForceEma:0.00}";
        }
        finally
        {
            _loadingHud = false;
        }
    }

    private void ApplyHud()
    {
        if (_loadingHud) return;
        if (HudIpBox is null || HudPortBox is null || HudFpsBox is null || HudPowerBox is null ||
            HudUnitsBox is null || ShowNotRacingBox is null || HudOpacitySlider is null ||
            HudToggleKeyBox is null || HudEditKeyBox is null || HudEditTriggerBox is null || HudGForceResetKeyBox is null ||
            HudThrottleEmaSlider is null || HudRpmEmaSlider is null || HudGEmaSlider is null ||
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

        s.ThrottleEma = HudThrottleEmaSlider.Value;
        s.RpmEma = HudRpmEmaSlider.Value;
        s.GForceEma = HudGEmaSlider.Value;
        HudThrottleEmaBox.Text = $"{s.ClampedThrottleEma:0.00}";
        HudRpmEmaBox.Text = $"{s.ClampedRpmEma:0.00}";
        HudGEmaBox.Text = $"{s.ClampedGForceEma:0.00}";

        var reset = HudGForceResetKeyBox.Text.Trim();
        if (reset.Length > 0) s.GForceResetHotkey = reset;

        SettingsStore.Save();
        HudService.Instance.ApplySettings();
    }

    private void OnHudEmaBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyEmaBoxes();
    }

    private void OnHudEmaBoxLostFocus(object sender, RoutedEventArgs e) => ApplyEmaBoxes();

    private void ApplyEmaBoxes()
    {
        if (_loadingHud || HudThrottleEmaBox is null) return;

        var s = HudService.Instance.Settings;
        var okT = double.TryParse(HudThrottleEmaBox.Text.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var t);
        var okR = double.TryParse(HudRpmEmaBox.Text.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var r);
        var okG = double.TryParse(HudGEmaBox.Text.Trim(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var g);

        _loadingHud = true;
        if (okT) HudThrottleEmaSlider.Value = Math.Clamp(t, 0.05, 1.0);
        if (okR) HudRpmEmaSlider.Value = Math.Clamp(r, 0.05, 1.0);
        if (okG) HudGEmaSlider.Value = Math.Clamp(g, 0.05, 1.0);
        _loadingHud = false;

        HudThrottleEmaBox.Text = $"{s.ClampedThrottleEma:0.00}";
        HudRpmEmaBox.Text = $"{s.ClampedRpmEma:0.00}";
        HudGEmaBox.Text = $"{s.ClampedGForceEma:0.00}";

        ApplyHud();
    }

    private void OnHudTextChanged(object sender, RoutedEventArgs e) => ApplyHud();
    private void OnHudSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyHud();
    private void OnHudSelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyHud();
    private void OnHudChecked(object sender, RoutedEventArgs e) => ApplyHud();

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingTheme || ThemeBox.SelectedItem is not ComboBoxItem item) return;
        var theme = item.Tag as string ?? ThemeManager.Dark;
        ThemeManager.Apply(theme);
    }

    private async void OnUpdateCarsClick(object sender, RoutedEventArgs e)
    {
        UpdateCarsButton.IsEnabled = false;
        try
        {
            var result = await CarTableUpdater.UpdateAsync();
            if (!result.Ok)
            {
                MessageBox.Show(Window.GetWindow(this)!, "更新失败：" + result.Error, "更新车型表",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (DataContext is MainViewModel vm) await vm.ReloadAfterCatalogUpdateAsync();
            Refresh();

            MessageBox.Show(Window.GetWindow(this)!,
                $"车型表已更新：{result.Entries} 条" + Environment.NewLine + result.Path, "更新车型表",
                MessageBoxButton.OK, MessageBoxImage.Information);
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
        Process.Start(new ProcessStartInfo("https://gitee.com/hx_zh/fh6-livery-viewer")
        {
            UseShellExecute = true,
        });
    }
}
