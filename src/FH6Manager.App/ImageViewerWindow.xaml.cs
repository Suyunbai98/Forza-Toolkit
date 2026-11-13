using System.IO;
using System.Windows;
using System.Windows.Input;
using FH6Manager.App.Services;

namespace FH6Manager.App;

public partial class ImageViewerWindow : Window
{
    private const double MinScale = 0.05;
    private const double MaxScale = 8.0;

    private Point _dragStart;
    private bool _dragging;

    public ImageViewerWindow(string imagePath, string title)
    {
        InitializeComponent();
        Title = title;

        try
        {
            Picture.Source = ThumbnailLoader.LoadBytes(File.ReadAllBytes(imagePath), 2400);
        }
        catch (Exception)
        {
            // 加载失败时保持空图
        }

        Loaded += (_, _) => FitToWindow();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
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
