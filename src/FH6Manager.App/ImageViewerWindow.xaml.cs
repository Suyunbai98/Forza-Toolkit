using System.Windows;
using System.Windows.Input;
using FH6Manager.App.Services;

namespace FH6Manager.App;

public partial class ImageViewerWindow : Window
{
    private const double MinScale = 0.05;
    private const double MaxScale = 8.0;

    private readonly string _imagePath;
    private CancellationTokenSource? _loadCts;
    private Point _dragStart;
    private bool _dragging;

    public ImageViewerWindow(string imagePath, string title)
    {
        InitializeComponent();
        Title = title;
        _imagePath = imagePath;

        Loaded += OnLoaded;
        Closed += OnClosed;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        try
        {
            var source = await Task.Run(() =>
                ThumbnailLoader.Load(
                    _imagePath,
                    maxWidth: 2400,
                    maxEdge: ThumbnailLoader.ViewerMaxEdge,
                    maxPixels: ThumbnailLoader.ViewerMaxPixels,
                    useCache: false,
                    cancellationToken: cts.Token),
                cts.Token);

            if (cts.IsCancellationRequested || source is null) return;

            Picture.Source = source;
            FitToWindow();
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭时取消
        }
        catch (Exception)
        {
            // 加载失败时保持空图
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        try { _loadCts?.Cancel(); } catch { /* 忽略 */ }
        _loadCts?.Dispose();
        _loadCts = null;
        Picture.Source = null;
    }

    private void FitToWindow()
    {
        if (Picture.Source is not { } source || Scroller.ViewportWidth <= 0) return;

        var scale = Math.Min(Scroller.ViewportWidth / source.Width, Scroller.ViewportHeight / source.Height);
        ApplyScale(Math.Min(1.0, scale));
        Scroller.ScrollToHorizontalOffset(0);
        Scroller.ScrollToVerticalOffset(0);
    }

    private void ApplyScale(double scale)
    {
        Zoom.ScaleX = Zoom.ScaleY = Math.Clamp(scale, MinScale, MaxScale);
        ZoomText.Text = $"{Zoom.ScaleX * 100:0}%";
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var factor = e.Delta > 0 ? 1.12 : 1 / 1.12;
        ApplyScale(Zoom.ScaleX * factor);
        e.Handled = true;
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => ApplyScale(Zoom.ScaleX * 1.2);
    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ApplyScale(Zoom.ScaleX / 1.2);
    private void OnActualClick(object sender, RoutedEventArgs e) => ApplyScale(1.0);
    private void OnFitClick(object sender, RoutedEventArgs e) => FitToWindow();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _dragStart = e.GetPosition(Scroller);
        Scroller.CaptureMouse();
        Cursor = Cursors.Hand;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragging = false;
        Scroller.ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;

        var current = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - (current.X - _dragStart.X));
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - (current.Y - _dragStart.Y));
        _dragStart = current;
    }
}
