using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Threading;
using FH6Manager.App.Hud;
using FH6Manager.App.Hud.Rendering;
using FH6Manager.App.Services;
using SkiaSharp;

namespace FH6Manager.App.Views;

public partial class TelemetryView : UserControl
{
    private readonly DispatcherTimer _statusTimer;
    private long _lastPackets;
    private DateTime _lastSampleAt = DateTime.UtcNow;
    private double _rate;
    private bool _loading;
    private bool _gLoading;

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
        RefreshGForce();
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

    private void RefreshGForce()
    {
        var service = HudService.Instance;
        var settings = service.Settings.GForce;

        _gLoading = true;

        if (GForceToggleButton is not null)
            GForceToggleButton.Content = service.IsGForceRunning ? "停止 G 值表" : "启动 G 值表";

        if (GForceStatusText is not null)
        {
            GForceStatusText.Text = service.IsGForceRunning
                ? (service.GForceWindow?.IsEditing == true ? "运行中 · 拖动定位" : "运行中")
                : "未启动";
        }

        if (GForceEditButton is not null)
        {
            GForceEditButton.Content = service.GForceWindow?.IsEditing == true ? "完成" : "编辑位置";
            GForceEditButton.IsEnabled = service.IsGForceRunning;
        }

        if (GForceColorHex is not null)
            GForceColorHex.Text = settings.Color;

        if (GForceColorBox is not null)
        {
            GForceColorBox.SelectedIndex = -1;
            for (var i = 0; i < GForceColorBox.Items.Count; i++)
            {
                if (GForceColorBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag as string, settings.Color, StringComparison.OrdinalIgnoreCase))
                {
                    GForceColorBox.SelectedIndex = i;
                    break;
                }
            }
        }

        if (GForceTrailBox is not null) GForceTrailBox.IsChecked = settings.TrailEnabled;

        if (GForceTrailSlider is not null)
        {
            GForceTrailSlider.Value = settings.ClampedTrailSeconds;
            GForceTrailText!.Text = $"{settings.ClampedTrailSeconds:0.0} s";
        }

        if (GForceScaleSlider is not null)
        {
            GForceScaleSlider.Value = settings.ClampedScale;
            GForceScaleText!.Text = $"{settings.ClampedScale * 100:0}%";
        }

        if (GForceBackdropSlider is not null)
        {
            GForceBackdropSlider.Value = settings.ClampedBackdrop;
            GForceBackdropText!.Text = $"{settings.ClampedBackdrop * 100:0}%";
        }

        if (GForceOpacitySlider is not null)
        {
            GForceOpacitySlider.Value = settings.ClampedOpacity;
            GForceOpacityText!.Text = $"{settings.ClampedOpacity * 100:0}%";
        }

        _gLoading = false;

        if (GForcePreviewImage is not null)
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private static ImageSource RenderGForcePreview(GForceSettings settings)
    {
        const int width = 220;
        const int height = 290;

        var renderer = new GForceRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        if (settings.TrailEnabled)
        {
            for (var i = 0; i < 10; i++)
            {
                var lat = -0.30f - i * 0.05f;
                var lon = 0.10f + i * 0.05f;
                renderer.Render(canvas, lat, lon, 1.32f, 0.92f, settings.Color,
                    true, settings.ClampedTrailSeconds, (float)settings.ClampedBackdrop);
            }
        }

        renderer.Render(canvas, -0.90f, 0.62f, 1.32f, 0.92f, settings.Color,
            settings.TrailEnabled, settings.ClampedTrailSeconds, (float)settings.ClampedBackdrop);

        var writeable = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        writeable.WritePixels(new Int32Rect(0, 0, width, height),
            bitmap.GetPixels(), bitmap.RowBytes * height, bitmap.RowBytes);
        writeable.Freeze();
        return writeable;
    }

    private void OnGForceToggleClick(object sender, RoutedEventArgs e)
    {
        var service = HudService.Instance;
        var settings = service.Settings.GForce;

        if (service.IsGForceRunning)
        {
            service.StopGForce();
            settings.Enabled = false;
        }
        else
        {
            if (service.StartGForce())
            {
                settings.Enabled = true;
            }
            else
            {
                MessageBox.Show(Window.GetWindow(this)!, service.LastError ?? "启动失败", "G 值表",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        SettingsStore.Save();
        RefreshGForce();
        UpdateStatus();
    }

    private void OnGForceColorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_gLoading || GForceColorBox?.SelectedItem is not ComboBoxItem item) return;

        var hex = item.Tag as string;
        if (string.IsNullOrWhiteSpace(hex)) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.Color = hex;
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        GForceColorHex.Text = hex;
        GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceColorHexKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyGForceColorHex();
    }

    private void OnGForceColorHexLostFocus(object sender, RoutedEventArgs e) => ApplyGForceColorHex();

    private void ApplyGForceColorHex()
    {
        if (_gLoading || GForceColorHex is null) return;

        var text = GForceColorHex.Text.Trim();
        if (!SKColor.TryParse(text, out var color))
        {
            GForceColorHex.Text = HudService.Instance.Settings.GForce.Color;
            return;
        }

        var hex = $"#{color.Red:X2}{color.Green:X2}{color.Blue:X2}";
        var settings = HudService.Instance.Settings.GForce;
        settings.Color = hex;
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        GForceColorHex.Text = hex;
        GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceTrailChanged(object sender, RoutedEventArgs e)
    {
        if (_gLoading || GForceTrailBox is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.TrailEnabled = GForceTrailBox.IsChecked == true;
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceTrailSecondsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceTrailText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.TrailSeconds = GForceTrailSlider.Value;
        GForceTrailText.Text = $"{settings.ClampedTrailSeconds:0.0} s";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceScaleText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.Scale = GForceScaleSlider.Value;
        GForceScaleText.Text = $"{settings.ClampedScale * 100:0}%";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceBackdropChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceBackdropText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.BackdropOpacity = GForceBackdropSlider.Value;
        GForceBackdropText.Text = $"{settings.ClampedBackdrop * 100:0}%";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceOpacityText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.Opacity = GForceOpacitySlider.Value;
        GForceOpacityText.Text = $"{settings.ClampedOpacity * 100:0}%";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
    }

    private void OnGForceResetClick(object sender, RoutedEventArgs e)
    {
        HudService.Instance.ResetGForcePosition();
        SettingsStore.Save();
    }

    private void OnGForceEditClick(object sender, RoutedEventArgs e)
    {
        HudService.Instance.ToggleGForceEditing();
        RefreshGForce();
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
