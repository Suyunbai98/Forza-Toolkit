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
    private bool _tLoading;
    private bool _sLoading;
    private bool _obsLoading;

    public TelemetryView()
    {
        InitializeComponent();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) =>
        {
            UpdateStatus();
            UpdateObsStatus();
            UpdateObsUrls();
        };

        Loaded += (_, _) =>
        {
            if (IsVisible)
            {
                _statusTimer.Start();
                RefreshAll();
            }
        };
        Unloaded += (_, _) => _statusTimer.Stop();

        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                _statusTimer.Start();
                RefreshAll();
            }
            else
            {
                _statusTimer.Stop();
            }
        };
    }

    private void RefreshAll()
    {
        RefreshScale();
        RefreshBackdrop();
        RefreshPreviews();
        RefreshGForce();
        RefreshTire();
        RefreshSuspension();
        RefreshObs();
        UpdateStatus();
    }

    private void RefreshObs()
    {
        _obsLoading = true;
        try
        {
            var s = HudService.Instance.Settings;
            ObsEnabledBox.IsChecked = s.ObsEnabled;
            ObsPortBox.Text = s.ClampedObsPort.ToString();
            ObsFpsBox.SelectedIndex = s.ClampedObsFps == 60 ? 1 : 0;
            ObsScaleBox.SelectedIndex = s.ClampedObsScale - 1;
        }
        finally
        {
            _obsLoading = false;
        }

        UpdateObsUrls();
        UpdateObsStatus();
    }

    private void UpdateObsUrls()
    {
        if (ObsHudUrlText is null) return;

        var service = HudService.Instance;
        var settings = service.Settings;
        var port = settings.ClampedObsPort;
        var baseUrl = $"http://127.0.0.1:{port}";
        ObsHudUrlText.Text = baseUrl + "/hud";
        ObsGForceUrlText.Text = baseUrl + "/gforce";
        ObsTireUrlText.Text = baseUrl + "/tire";
        ObsSuspensionUrlText.Text = baseUrl + "/suspension";

        var obsScale = settings.ClampedObsScale;
        SetObsSize(ObsHudSizeText, service.Preset.DesignSize.Width, service.Preset.DesignSize.Height,
            Math.Max(settings.Current.ClampedScale, obsScale));
        SetObsSize(ObsGForceSizeText, GForceRenderer.DesignWidth, GForceRenderer.DesignHeight,
            Math.Max(settings.GForce.ClampedScale, obsScale));
        SetObsSize(ObsTireSizeText, TireInfoRenderer.DesignWidth, TireInfoRenderer.DesignHeight,
            Math.Max(settings.Tire.ClampedScale, obsScale));
        SetObsSize(ObsSuspensionSizeText, SuspensionRenderer.DesignWidth, SuspensionRenderer.DesignHeight,
            Math.Max(settings.Suspension.ClampedScale, obsScale));
    }

    private static void SetObsSize(TextBlock target, float width, float height, double scale) =>
        target.Text = $"推荐 {(int)Math.Round(width * scale)} × {(int)Math.Round(height * scale)}";

    private void UpdateObsStatus()
    {
        if (ObsStatusText is null || ObsEnabledBox is null || ObsErrorText is null) return;

        var service = HudService.Instance;
        if (!service.Settings.ObsEnabled)
        {
            ObsStatusText.Text = "未开启（不占用端口）";
            ObsErrorText.Visibility = Visibility.Collapsed;
            return;
        }

        if (service.IsObsRunning)
        {
            ObsStatusText.Text = $"运行中 · 已连接 {service.ObsTotalConnections} 个源";
            ObsErrorText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ObsStatusText.Text = "服务未运行";
            ObsErrorText.Text = service.ObsError ?? "OBS 浏览器源启动失败";
            ObsErrorText.Visibility = Visibility.Visible;
        }
    }

    private void OnObsEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_obsLoading || ObsEnabledBox is null) return;
        HudService.Instance.SetObsEnabled(ObsEnabledBox.IsChecked == true);
        UpdateObsUrls();
        UpdateObsStatus();
    }

    private void OnObsSettingsChanged(object sender, RoutedEventArgs e)
    {
        if (_obsLoading || ObsPortBox is null || ObsFpsBox is null || ObsScaleBox is null) return;

        if (!int.TryParse(ObsPortBox.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            ObsPortBox.Text = HudService.Instance.Settings.ClampedObsPort.ToString();
            UpdateObsStatus();
            return;
        }

        var settings = HudService.Instance.Settings;
        settings.ObsPort = port;
        settings.ObsFps = ObsFpsBox.SelectedIndex == 1 ? 60 : 30;
        settings.ObsScale = ObsScaleBox.SelectedIndex switch { 0 => 1, 2 => 3, _ => 2 };
        SettingsStore.Save();
        HudService.Instance.ApplyObsSettings();

        ObsPortBox.Text = settings.ClampedObsPort.ToString();
        UpdateObsUrls();
        UpdateObsStatus();
    }

    private void OnObsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnObsSettingsChanged(sender, e);
    }

    private void OnCopyObsLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string channel }) return;
        var port = HudService.Instance.Settings.ClampedObsPort;
        try
        {
            Clipboard.SetText($"http://127.0.0.1:{port}/{channel}");
        }
        catch (Exception)
        {
            // 剪贴板被占用时忽略
        }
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
        UpdatePresetSelection();
    }

    private void RefreshGForce()
    {
        var service = HudService.Instance;
        var settings = service.Settings.GForce;

        _gLoading = true;

        if (GForceEnabledBox is not null)
            GForceEnabledBox.IsChecked = settings.Enabled;

        if (GForceStatusText is not null)
        {
            GForceStatusText.Text = service.IsGForceRunning
                ? (service.GForceWindow?.IsEditing == true ? "运行中 · 拖动定位" : "运行中")
                : (service.IsRunning ? "已勾选，未显示" : "主 HUD 未启动");
        }

        if (GForceHintText is not null)
        {
            GForceHintText.Text = $"F9 编辑位置 · {service.Settings.GForceResetHotkey} 复位最大值";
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

        if (GForcePreviewImage is { IsVisible: true })
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void RefreshTire()
    {
        var service = HudService.Instance;
        var settings = service.Settings.Tire;

        _tLoading = true;

        if (TireEnabledBox is not null) TireEnabledBox.IsChecked = settings.Enabled;

        if (TireStatusText is not null)
        {
            TireStatusText.Text = service.IsTireRunning
                ? (service.TireWindow?.IsEditing == true ? "运行中 · 拖动定位" : "运行中")
                : (service.IsRunning ? "已勾选，未显示" : "主 HUD 未启动");
        }

        if (TireUnitBox is not null) TireUnitBox.SelectedIndex = settings.Unit.Equals("F", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        if (TireScaleSlider is not null)
        {
            TireScaleSlider.Value = settings.ClampedScale;
            TireScaleText!.Text = $"{settings.ClampedScale * 100:0}%";
        }

        if (TireBackdropSlider is not null)
        {
            TireBackdropSlider.Value = settings.ClampedBackdrop;
            TireBackdropText!.Text = $"{settings.ClampedBackdrop * 100:0}%";
        }

        if (TireOpacitySlider is not null)
        {
            TireOpacitySlider.Value = settings.ClampedOpacity;
            TireOpacityText!.Text = $"{settings.ClampedOpacity * 100:0}%";
        }

        if (TireHintText is not null)
            TireHintText.Text = "F9 编辑位置";

        _tLoading = false;

        if (TirePreviewImage is { IsVisible: true })
            TirePreviewImage.Source = RenderTirePreview(settings);
    }

    private void RefreshSuspension()
    {
        var service = HudService.Instance;
        var settings = service.Settings.Suspension;

        _sLoading = true;

        if (SuspensionEnabledBox is not null) SuspensionEnabledBox.IsChecked = settings.Enabled;

        if (SuspensionStatusText is not null)
        {
            SuspensionStatusText.Text = service.IsSuspensionRunning
                ? (service.SuspensionWindow?.IsEditing == true ? "运行中 · 拖动定位" : "运行中")
                : (service.IsRunning ? "已勾选，未显示" : "主 HUD 未启动");
        }

        if (SuspensionScaleSlider is not null)
        {
            SuspensionScaleSlider.Value = settings.ClampedScale;
            SuspensionScaleText!.Text = $"{settings.ClampedScale * 100:0}%";
        }

        if (SuspensionBackdropSlider is not null)
        {
            SuspensionBackdropSlider.Value = settings.ClampedBackdrop;
            SuspensionBackdropText!.Text = $"{settings.ClampedBackdrop * 100:0}%";
        }

        if (SuspensionOpacitySlider is not null)
        {
            SuspensionOpacitySlider.Value = settings.ClampedOpacity;
            SuspensionOpacityText!.Text = $"{settings.ClampedOpacity * 100:0}%";
        }

        if (SuspensionHintText is not null) SuspensionHintText.Text = "F9 编辑位置";

        _sLoading = false;

        if (SuspensionPreviewImage is { IsVisible: true })
            SuspensionPreviewImage.Source = RenderSuspensionPreview(settings);
    }

    private static ImageSource RenderSuspensionPreview(SuspensionSettings settings)
    {
        const int width = 190;
        const int height = 160;

        using var renderer = new SuspensionRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        renderer.Render(canvas, 0.55f, 0.53f, 0.78f, 0.77f, (float)settings.ClampedBackdrop);

        var writeable = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        writeable.WritePixels(new Int32Rect(0, 0, width, height),
            bitmap.GetPixels(), bitmap.RowBytes * height, bitmap.RowBytes);
        writeable.Freeze();
        return writeable;
    }

    private void OnSuspensionEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_sLoading || SuspensionEnabledBox is null) return;

        HudService.Instance.SetSuspensionEnabled(SuspensionEnabledBox.IsChecked == true);
        RefreshSuspension();
        UpdateStatus();
    }

    private void OnSuspensionScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sLoading || SuspensionScaleText is null) return;

        var settings = HudService.Instance.Settings.Suspension;
        settings.Scale = SuspensionScaleSlider.Value;
        SuspensionScaleText.Text = $"{settings.ClampedScale * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        UpdateObsUrls();
        if (SuspensionPreviewImage is { IsVisible: true })
            SuspensionPreviewImage.Source = RenderSuspensionPreview(settings);
    }

    private void OnSuspensionBackdropChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sLoading || SuspensionBackdropText is null) return;

        var settings = HudService.Instance.Settings.Suspension;
        settings.BackdropOpacity = SuspensionBackdropSlider.Value;
        SuspensionBackdropText.Text = $"{settings.ClampedBackdrop * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        if (SuspensionPreviewImage is { IsVisible: true })
            SuspensionPreviewImage.Source = RenderSuspensionPreview(settings);
    }

    private void OnSuspensionOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sLoading || SuspensionOpacityText is null) return;

        var settings = HudService.Instance.Settings.Suspension;
        settings.Opacity = SuspensionOpacitySlider.Value;
        SuspensionOpacityText.Text = $"{settings.ClampedOpacity * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
    }

    private void OnSuspensionResetClick(object sender, RoutedEventArgs e)
    {
        HudService.Instance.ResetSuspensionPosition();
        SettingsStore.Save();
    }

    private static ImageSource RenderTirePreview(TireSettings settings)
    {
        const int width = 220;
        const int height = 230;

        using var renderer = new TireInfoRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        renderer.Render(canvas, 82, 86, 74, 105, 0.42f, 0.42f, 0.39f, 0.39f,
            settings.Unit, (float)settings.ClampedBackdrop);

        var writeable = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        writeable.WritePixels(new Int32Rect(0, 0, width, height),
            bitmap.GetPixels(), bitmap.RowBytes * height, bitmap.RowBytes);
        writeable.Freeze();
        return writeable;
    }

    private void OnTireEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_tLoading || TireEnabledBox is null) return;

        HudService.Instance.SetTireEnabled(TireEnabledBox.IsChecked == true);
        RefreshTire();
        UpdateStatus();
    }

    private void OnTireUnitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_tLoading || TireUnitBox is null) return;

        var settings = HudService.Instance.Settings.Tire;
        settings.Unit = TireUnitBox.SelectedIndex == 1 ? "F" : "C";
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        RefreshTire();
    }

    private void OnTireScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tLoading || TireScaleText is null) return;

        var settings = HudService.Instance.Settings.Tire;
        settings.Scale = TireScaleSlider.Value;
        TireScaleText.Text = $"{settings.ClampedScale * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        UpdateObsUrls();
        if (TirePreviewImage is { IsVisible: true })
            TirePreviewImage.Source = RenderTirePreview(settings);
    }

    private void OnTireBackdropChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tLoading || TireBackdropText is null) return;

        var settings = HudService.Instance.Settings.Tire;
        settings.BackdropOpacity = TireBackdropSlider.Value;
        TireBackdropText.Text = $"{settings.ClampedBackdrop * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        if (TirePreviewImage is { IsVisible: true })
            TirePreviewImage.Source = RenderTirePreview(settings);
    }

    private void OnTireOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_tLoading || TireOpacityText is null) return;

        var settings = HudService.Instance.Settings.Tire;
        settings.Opacity = TireOpacitySlider.Value;
        TireOpacityText.Text = $"{settings.ClampedOpacity * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
    }

    private void OnTireResetClick(object sender, RoutedEventArgs e)
    {
        HudService.Instance.ResetTirePosition();
        SettingsStore.Save();
    }

    private static ImageSource RenderGForcePreview(GForceSettings settings)
    {
        const int width = 220;
        const int height = 290;

        using var renderer = new GForceRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        if (settings.TrailEnabled)
        {
            for (var i = 0; i < 10; i++)
            {
                var lat = -0.30f - i * 0.05f;
                var lon = 0.10f + i * 0.05f;
                var g = MathF.Sqrt(lat * lat + lon * lon);
                renderer.Render(canvas, lat, lon, g, 1.32f, settings.Color,
                    true, settings.ClampedTrailSeconds, (float)settings.ClampedBackdrop);
            }
        }

        renderer.Render(canvas, -0.90f, 0.62f, 1.10f, 1.32f, settings.Color,
            settings.TrailEnabled, settings.ClampedTrailSeconds, (float)settings.ClampedBackdrop);

        var writeable = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        writeable.WritePixels(new Int32Rect(0, 0, width, height),
            bitmap.GetPixels(), bitmap.RowBytes * height, bitmap.RowBytes);
        writeable.Freeze();
        return writeable;
    }

    private void OnGForceEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_gLoading || GForceEnabledBox is null) return;

        HudService.Instance.SetGForceEnabled(GForceEnabledBox.IsChecked == true);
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
        if (GForcePreviewImage is { IsVisible: true })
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
        if (GForcePreviewImage is { IsVisible: true })
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceTrailChanged(object sender, RoutedEventArgs e)
    {
        if (_gLoading || GForceTrailBox is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.TrailEnabled = GForceTrailBox.IsChecked == true;
        SettingsStore.Save();
        HudService.Instance.ApplySettings();
        if (GForcePreviewImage is { IsVisible: true })
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceTrailSecondsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceTrailText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.TrailSeconds = GForceTrailSlider.Value;
        GForceTrailText.Text = $"{settings.ClampedTrailSeconds:0.0} s";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        if (GForcePreviewImage is { IsVisible: true })
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceScaleText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.Scale = GForceScaleSlider.Value;
        GForceScaleText.Text = $"{settings.ClampedScale * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        UpdateObsUrls();
        if (GForcePreviewImage is { IsVisible: true })
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceBackdropChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceBackdropText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.BackdropOpacity = GForceBackdropSlider.Value;
        GForceBackdropText.Text = $"{settings.ClampedBackdrop * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        if (GForcePreviewImage is { IsVisible: true })
            GForcePreviewImage.Source = RenderGForcePreview(settings);
    }

    private void OnGForceOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_gLoading || GForceOpacityText is null) return;

        var settings = HudService.Instance.Settings.GForce;
        settings.Opacity = GForceOpacitySlider.Value;
        GForceOpacityText.Text = $"{settings.ClampedOpacity * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
    }

    private void OnGForceResetClick(object sender, RoutedEventArgs e)
    {
        HudService.Instance.ResetGForcePosition();
        SettingsStore.Save();
    }

    private void UpdatePresetSelection()
    {
        var currentId = HudService.Instance.Preset.Id;

        void Mark(Border card, UIElement badge, bool selected)
        {
            card.SetResourceReference(Border.BorderBrushProperty, selected ? "Accent" : "CardBorder");
            card.BorderThickness = new Thickness(selected ? 1.5 : 1);
            badge.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }

        var classicSelected = currentId == "racing-classic";
        Mark(PresetClassicCard, PresetClassicBadge, classicSelected);

        // 竞速经典为无底板设计：隐藏底板透明度滑块，避免误以为调节无效。
        BackdropRow.Visibility = classicSelected ? Visibility.Collapsed : Visibility.Visible;
        BackdropHint.Visibility = classicSelected ? Visibility.Visible : Visibility.Collapsed;

        Mark(PresetDetailedCard, PresetDetailedBadge, currentId == "detailed-info");
        Mark(PresetF1Card, PresetF1Badge, currentId == "f1-classic");
        Mark(PresetAeroCurveCard, PresetAeroCurveBadge, currentId == "aero-curve");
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

    private void OnPresetAeroCurveClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        HudService.Instance.SetPreset("aero-curve");
        RefreshAll();
        UpdateStatus();
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        if (!HudService.Instance.TogglePreview())
        {
            MessageBox.Show(Window.GetWindow(this)!, HudService.Instance.LastError ?? "无法进入预览模式", "预览",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }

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
                MessageBox.Show(Window.GetWindow(this)!, HudService.Instance.LastError ?? "启动失败", "仪表盘",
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
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        RefreshPreviews();
        UpdateObsUrls();
    }

    private void OnBackdropChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || BackdropSlider is null || BackdropText is null) return;

        var settings = HudService.Instance.Settings;
        settings.Current.BackdropOpacity = BackdropSlider.Value;
        BackdropText.Text = $"{settings.Current.BackdropOpacity * 100:0}%";
        SettingsStore.SaveDebounced();
        HudService.Instance.ApplySettings();
        RefreshPreviews();
    }

    private void UpdateStatus()
    {
        var service = HudService.Instance;
        var running = service.IsRunning;

        ToggleButton.Content = running ? "停止仪表盘" : "启动仪表盘";
        PreviewButton.Content = service.IsPreviewMode ? "退出预览" : "预览模式";
        StatusText.Text = service.IsPreviewMode ? "预览中 · 拖动定位请按 F9" : (running ? "运行中" : "未启动");
        StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, running ? "Accent" : "TextGhost");

        var settings = service.Settings;
        EndpointText.Text = $"监听 {settings.ListenAddress}:{settings.Port} · {settings.ClampedFps} Hz · " +
                            $"预设 {service.Preset.Name} · 缩放 {settings.Current.ClampedScale * 100:0}%";

        var hotkeyError = service.Window?.HotkeyError;
        if (!string.IsNullOrWhiteSpace(hotkeyError))
        {
            HotkeyErrorText.Text = hotkeyError;
            HotkeyErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            HotkeyErrorText.Visibility = Visibility.Collapsed;
        }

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
