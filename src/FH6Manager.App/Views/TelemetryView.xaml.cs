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
    private bool _loadingScale;

    public TelemetryView()
    {
        InitializeComponent();



        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();

        Loaded += (_, _) =>
        {
            RefreshScale();
            RefreshPreviews();
        };
        Unloaded += (_, _) => _statusTimer.Stop();

        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                RefreshScale();
                RefreshPreviews();
                UpdateStatus();
            }
        };
    }

    private void RefreshScale()
    {
        _loadingScale = true;
        ScaleSlider.Value = HudService.Instance.Settings.ClampedScale;
        ScaleText.Text = $"{HudService.Instance.Settings.ClampedScale * 100:0}%";
        _loadingScale = false;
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

    private void RefreshPreviews()
    {
        var settings = HudService.Instance.Settings;
        var unit = settings.Units.Equals("mph", StringComparison.OrdinalIgnoreCase) ? "MPH" : "KM/H";
        EffectPreviewImage.Source = HudPreview.Render(1.2, unit);
        Preset01Image.Source = HudPreview.Render(0.86, unit);
    }

    private void OnScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingScale || ScaleSlider is null || ScaleText is null) return;

        var settings = HudService.Instance.Settings;
        settings.Scale = ScaleSlider.Value;
        ScaleText.Text = $"{settings.ClampedScale * 100:0}%";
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
                           $"缩放 {settings.ClampedScale * 100:0}%";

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

        RateText.Text = $"{_rate:0.0} 包/秒";
    }
}
