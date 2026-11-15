using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FH6Manager.App.Hud;
using FH6Manager.App.Services;

namespace FH6Manager.App.Views;

public partial class TelemetryView : UserControl
{
    private readonly DispatcherTimer _statusTimer;
    private long _lastPackets;
    private DateTime _lastSampleAt = DateTime.UtcNow;
    private double _rate;
    private bool _loading;

    public TelemetryView()
    {
        InitializeComponent();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();

        Loaded += (_, _) => RefreshAll();
        Unloaded += (_, _) => _statusTimer.Stop();

        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) RefreshAll();
        };
    }

    private void RefreshAll()
    {
        RefreshScale();
        RefreshBackdrop();
        RefreshPreviews();
        UpdateStatus();
    }

    private void RefreshScale()
    {
        _loading = true;
        ScaleSlider.Value = HudService.Instance.Settings.Current.ClampedScale;
        ScaleText.Text = $"{HudService.Instance.Settings.Current.ClampedScale * 100:0}%";
        _loading = false;
    }

    private void RefreshBackdrop()
    {
        _loading = true;
        BackdropSlider.Value = Math.Clamp(HudService.Instance.Settings.Current.BackdropOpacity, 0, 1);
        BackdropText.Text = $"{BackdropSlider.Value * 100:0}%";
        _loading = false;
    }

    private void RefreshPreviews()
    {
        var service = HudService.Instance;
        var settings = service.Settings;
        var unit = settings.Units.Equals("mph", StringComparison.OrdinalIgnoreCase) ? "MPH" : "KM/H";
        var backdrop = (float)settings.Current.BackdropOpacity;

        var current = service.Preset;
        var previewScale = 420.0 / Math.Max(current.DesignSize.Width, current.DesignSize.Height);
        EffectPreviewImage.Width = current.DesignSize.Width * previewScale;
        EffectPreviewImage.Height = current.DesignSize.Height * previewScale;
        EffectPreviewImage.Source = HudPreview.Render(current, previewScale, unit, backdrop);

        var classic = HudPreset.Get("racing-classic");
        var detailed = HudPreset.Get("detailed-info");
        var f1 = HudPreset.Get("f1-classic");
        PresetClassicImage.Source = HudPreview.Render(classic, 360.0 / classic.DesignSize.Width, unit, backdrop);
        PresetDetailedImage.Source = HudPreview.Render(detailed, 360.0 / detailed.DesignSize.Width, unit, backdrop);
        PresetF1Image.Source = HudPreview.Render(f1, 360.0 / f1.DesignSize.Width, unit, backdrop);

        UpdatePresetSelection();
    }

    private void UpdatePresetSelection()
    {
        var currentId = HudService.Instance.Preset.Id;
        var accent = (Brush)FindResource("Accent");
        var border = (Brush)FindResource("CardBorder");

        var classicSelected = currentId == "racing-classic";
        PresetClassicCard.BorderBrush = classicSelected ? accent : border;
        PresetClassicCard.BorderThickness = new Thickness(classicSelected ? 1.5 : 1);
        PresetClassicBadge.Visibility = classicSelected ? Visibility.Visible : Visibility.Collapsed;

        var detailedSelected = currentId == "detailed-info";
        PresetDetailedCard.BorderBrush = detailedSelected ? accent : border;
        PresetDetailedCard.BorderThickness = new Thickness(detailedSelected ? 1.5 : 1);
        PresetDetailedBadge.Visibility = detailedSelected ? Visibility.Visible : Visibility.Collapsed;

        var f1Selected = currentId == "f1-classic";
        PresetF1Card.BorderBrush = f1Selected ? accent : border;
        PresetF1Card.BorderThickness = new Thickness(f1Selected ? 1.5 : 1);
        PresetF1Badge.Visibility = f1Selected ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPresetClassicClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        HudService.Instance.SetPreset("racing-classic");
        RefreshAll();
        UpdateStatus();
    }

    private void OnPresetDetailedClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        HudService.Instance.SetPreset("detailed-info");
        RefreshAll();
        UpdateStatus();
    }

    private void OnPresetF1Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        HudService.Instance.SetPreset("f1-classic");
        RefreshAll();
        UpdateStatus();
    }

    private void OnToggleHudClick(object sender, RoutedEventArgs e)
    {
        if (HudService.Instance.IsRunning)
        {
            HudService.Instance.Stop();
            HudService.Instance.Settings.Enabled = false;
        }
        else
        {
            if (HudService.Instance.Start()) HudService.Instance.Settings.Enabled = true;
            else
                MessageBox.Show(Window.GetWindow(this)!, HudService.Instance.LastError ?? "启动失败", "HUD",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        SettingsStore.Save();
        UpdateStatus();
    }

    private void OnResetPositionClick(object sender, RoutedEventArgs e)
    {
        HudService.Instance.ResetPosition();
        SettingsStore.Save();
    }

    private void OnScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || ScaleSlider is null || ScaleText is null) return;

        var settings = HudService.Instance.Settings;
        settings.Current.Scale = ScaleSlider.Value;
        ScaleText.Text = $"{settings.Current.ClampedScale * 100:0}%";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        RefreshPreviews();
    }

    private void OnBackdropChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || BackdropSlider is null || BackdropText is null) return;

        var settings = HudService.Instance.Settings;
        settings.Current.BackdropOpacity = BackdropSlider.Value;
        BackdropText.Text = $"{settings.Current.BackdropOpacity * 100:0}%";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        RefreshPreviews();
    }

    private void UpdateStatus()
    {
        var service = HudService.Instance;
        var running = service.IsRunning;

        ToggleButton.Content = running ? "停止 HUD" : "启动 HUD";
        StatusText.Text = running ? "运行中" : "未启动";
        StatusDot.Fill = running ? (Brush)FindResource("Accent") : (Brush)FindResource("TextGhost");

        var settings = service.Settings;
        EndpointText.Text = $"监听 {settings.ListenAddress}:{settings.Port} · {settings.ClampedFps} Hz · " +
                            $"预设 {service.Preset.Name} · 缩放 {settings.Current.ClampedScale * 100:0}%";

        if (!running || service.Hub is null)
        {
            RateText.Text = string.Empty;
            _rate = 0;
            _lastPackets = 0;
            _lastSampleAt = DateTime.UtcNow;
            return;
        }

        var total = service.Hub.Packets;
        var now = DateTime.UtcNow;
        var elapsed = (now - _lastSampleAt).TotalSeconds;
        if (elapsed >= 0.4)
        {
            _rate = (total - _lastPackets) / elapsed;
            _lastPackets = total;
            _lastSampleAt = now;
        }

        RateText.Text = $"{_rate:0.0} 包/秒 · 渲染 {service.LastRenderMs:0.0} ms";
    }
}
