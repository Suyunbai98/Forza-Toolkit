using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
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
            HudPortBox.Text = s.Port.ToString();
            HudFpsBox.SelectedIndex = s.ClampedFps == 30 ? 1 : 0;
            HudUnitsBox.SelectedIndex = s.Units.Equals("mph", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            HudScaleSlider.Value = s.ClampedScale;
            HudOpacitySlider.Value = s.ClampedOpacity;
            ShowNotRacingBox.IsChecked = s.ShowWhenNotRacing;
            HudToggleKeyBox.Text = s.ToggleHotkey;
            HudEditKeyBox.Text = s.EditHotkey;
            HudScaleText.Text = $"{s.ClampedScale * 100:0}%";
        }
        finally
        {
            _loadingHud = false;
        }

        UpdateHudState();
    }

    private void UpdateHudState()
    {
        var running = HudService.Instance.IsRunning;
        HudStartButton.Content = running ? "停止 HUD" : "启动 HUD";
        HudStateText.Text = running ? "运行中 · 置顶 + 点击穿透" : "未启动";

        if (!string.IsNullOrWhiteSpace(HudService.Instance.LastError))
            HudStateText.Text += " · " + HudService.Instance.LastError;
    }

    private void ApplyHud()
    {
        if (_loadingHud) return;
        if (HudPortBox is null || HudFpsBox is null || HudUnitsBox is null || HudScaleSlider is null ||
            HudOpacitySlider is null || ShowNotRacingBox is null || HudToggleKeyBox is null ||
            HudEditKeyBox is null || HudScaleText is null)
        {
            return;
        }

        var s = HudService.Instance.Settings;

        if (int.TryParse(HudPortBox.Text, out var port) && port is > 0 and < 65536)
            s.Port = port;

        s.Fps = HudFpsBox.SelectedIndex == 1 ? 30 : 60;
        s.Units = HudUnitsBox.SelectedIndex == 1 ? "mph" : "kmh";
        s.Scale = HudScaleSlider.Value;
        s.Opacity = HudOpacitySlider.Value;
        s.ShowWhenNotRacing = ShowNotRacingBox.IsChecked == true;

        var toggle = HudToggleKeyBox.Text.Trim();
        if (toggle.Length > 0) s.ToggleHotkey = toggle;

        var edit = HudEditKeyBox.Text.Trim();
        if (edit.Length > 0) s.EditHotkey = edit;

        HudScaleText.Text = $"{s.ClampedScale * 100:0}%";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        UpdateHudState();
    }

    private void OnHudTextChanged(object sender, RoutedEventArgs e) => ApplyHud();
    private void OnHudSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => ApplyHud();
    private void OnHudSelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyHud();
    private void OnHudChecked(object sender, RoutedEventArgs e) => ApplyHud();

    private void OnHudStartClick(object sender, RoutedEventArgs e)
    {
        if (HudService.Instance.IsRunning)
        {
            HudService.Instance.Stop();
            HudService.Instance.Settings.Enabled = false;
        }
        else
        {
            ApplyHud();

            if (HudService.Instance.Start())
            {
                HudService.Instance.Settings.Enabled = true;
            }
            else
            {
                MessageBox.Show(Window.GetWindow(this)!, HudService.Instance.LastError ?? "启动失败", "HUD",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        SettingsStore.Save();
        UpdateHudState();
    }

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
