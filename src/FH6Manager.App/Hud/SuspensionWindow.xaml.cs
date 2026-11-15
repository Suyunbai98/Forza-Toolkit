using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using FH6Manager.App.Hud.Rendering;

namespace FH6Manager.App.Hud;

public partial class SuspensionWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly SuspensionSettings _settings;
    private IntPtr _hwnd;
    private HwndSource? _source;

    public event Action? PositionChanged;

    public bool IsEditing { get; private set; }

    public SuspensionWindow(SuspensionSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        Width = SuspensionRenderer.DesignWidth * settings.ClampedScale;
        Height = SuspensionRenderer.DesignHeight * settings.ClampedScale;
        Opacity = settings.ClampedOpacity;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
        MouseLeftButtonUp += OnMouseLeftButtonUp;
    }

    public void SetFrame(System.Windows.Media.ImageSource image)
    {
        if (!ReferenceEquals(HudImage.Source, image))
            HudImage.Source = image;
    }

    public void ApplySettings()
    {
        Width = SuspensionRenderer.DesignWidth * _settings.ClampedScale;
        Height = SuspensionRenderer.DesignHeight * _settings.ClampedScale;
        Opacity = _settings.ClampedOpacity;
        ClampToWorkArea();
    }

    public void SetEditing(bool editing)
    {
        IsEditing = editing;
        SetClickThrough(!editing);
        Opacity = editing ? 1.0 : _settings.ClampedOpacity;
        Cursor = editing ? Cursors.SizeAll : Cursors.Arrow;

        if (!editing) PositionChanged?.Invoke();
    }

    public void ResetPosition()
    {
        _settings.X = double.NaN;
        _settings.Y = double.NaN;
        PositionFromSettings();
    }

    public void EnsureTopmost()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        ApplyExtendedStyle();
        PositionFromSettings();
        EnsureTopmost();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    private void ApplyExtendedStyle()
    {
        if (_hwnd == IntPtr.Zero) return;

        var style = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        style |= WsExLayered | WsExToolWindow | WsExNoActivate;
        if (!IsEditing) style |= WsExTransparent;
        else style &= ~(long)WsExTransparent;

        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(style));
    }

    private void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero) return;

        var style = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        if (clickThrough) style |= WsExTransparent;
        else style &= ~(long)WsExTransparent;

        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(style));
    }

    private void PositionFromSettings()
    {
        var area = SystemParameters.WorkArea;

        if (double.IsNaN(_settings.X) || double.IsNaN(_settings.Y))
        {
            Left = area.Left + 504;
            Top = area.Bottom - Height - 24;
        }
        else
        {
            Left = Math.Clamp(_settings.X, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(_settings.Y, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
    }

    private void ClampToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
        Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEditing) return;
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsEditing) PositionChanged?.Invoke();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) => IntPtr.Zero;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
