using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;

namespace FH6Manager.App.Hud;

public partial class HudWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExLayered = 0x00080000;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;

    private static readonly IntPtr HwndTopmost = new(-1);

    private readonly HudSettings _settings;
    private IntPtr _hwnd;
    private HwndSource? _source;
    private bool _clickThrough = true;
    private double _designWidth = 450;
    private double _designHeight = 140;
    private DispatcherTimer? _holdWatch;
    private DateTime _holdStartedAt;
    private uint _editVk;

    public event Action? ToggleHotkeyPressed;
    public event Action? EditHotkeyPressed;
    public event Action? PositionChanged;
    public event Action? GForceResetHotkeyPressed;
    public event Action<bool>? EditStateChanged;

    public bool IsEditing { get; private set; }
    public string? HotkeyError { get; private set; }

    public HudWindow(HudSettings settings)
    {
        InitializeComponent();
        _settings = settings;

        ApplyDesignSize();
        Width = _designWidth * settings.Current.ClampedScale;
        Height = _designHeight * settings.Current.ClampedScale;
        Opacity = settings.Current.ClampedOpacity;

        SourceInitialized += OnSourceInitialized;
        Closed += OnClosed;
        MouseLeftButtonDown += OnMouseLeftButtonDown;
    }

    public void SetFrame(ImageSource image)
    {
        if (!ReferenceEquals(HudImage.Source, image))
            HudImage.Source = image;
    }

    public void ApplySettings()
    {
        ApplyDesignSize();
        Width = _designWidth * _settings.Current.ClampedScale;
        Height = _designHeight * _settings.Current.ClampedScale;
        Opacity = _settings.Current.ClampedOpacity;
        ClampToWorkArea();
    }

    private void ApplyDesignSize()
    {
        var preset = HudPreset.Get(_settings.PresetId);
        _designWidth = preset.DesignSize.Width;
        _designHeight = preset.DesignSize.Height;
    }

    public void ApplyPresetPosition() => PositionFromSettings();

    public void ResetPosition()
    {
        _settings.Current.X = double.NaN;
        _settings.Current.Y = double.NaN;
        PositionFromSettings();
    }

    private void ClampToWorkArea()
    {
        // 越界保护用整个虚拟桌面（多显示器），而不是主屏 WorkArea。
        Left = HudPlacement.ClampLeft(Left, Width);
        Top = HudPlacement.ClampTop(Top, Height);
    }

    public void EnsureTopmost()
    {
        if (_hwnd == IntPtr.Zero) return;
        SetWindowPos(_hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
    }

    public void SetClickThrough(bool clickThrough)
    {
        _clickThrough = clickThrough;
        ApplyExtendedStyle();
    }

    public void SetEditing(bool editing)
    {
        if (IsEditing == editing) return;

        IsEditing = editing;
        SetClickThrough(!editing);

        if (editing)
        {
            Opacity = 1.0;
            Cursor = Cursors.SizeAll;
        }
        else
        {
            Opacity = _settings.Current.ClampedOpacity;
            Cursor = Cursors.Arrow;
            PositionChanged?.Invoke();
        }

        EditStateChanged?.Invoke(editing);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        ApplyExtendedStyle();
        PositionFromSettings();
        RegisterHotkeys();

        EnsureTopmost();
    }

    private void ApplyExtendedStyle()
    {
        if (_hwnd == IntPtr.Zero) return;

        var style = GetWindowLongPtr(_hwnd, GwlExStyle).ToInt64();
        style |= WsExLayered | WsExToolWindow | WsExNoActivate;

        if (_clickThrough) style |= WsExTransparent;
        else style &= ~(long)WsExTransparent;

        SetWindowLongPtr(_hwnd, GwlExStyle, new IntPtr(style));
    }

    private void PositionFromSettings()
    {
        var area = SystemParameters.WorkArea;

        if (double.IsNaN(_settings.Current.X) || double.IsNaN(_settings.Current.Y))
        {
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - Height - 24;
        }
        else
        {
            Left = HudPlacement.ClampLeft(_settings.Current.X, Width);
            Top = HudPlacement.ClampTop(_settings.Current.Y, Height);
        }
    }

    private void RegisterHotkeys()
    {
        HotkeyError = null;

        var toggleVk = HotkeyParser.ParseVirtualKey(_settings.ToggleHotkey);
        var editVk = HotkeyParser.ParseVirtualKey(_settings.EditHotkey);
        _editVk = editVk;

        if (toggleVk == 0 || !RegisterHotKey(_hwnd, 1, ModNoRepeat, toggleVk))
            HotkeyError = $"无法注册热键 {_settings.ToggleHotkey}（可能被占用）";

        if (editVk == 0 || !RegisterHotKey(_hwnd, 2, ModNoRepeat, editVk))
            HotkeyError = (HotkeyError is null ? "" : HotkeyError + "；") +
                          $"无法注册热键 {_settings.EditHotkey}（可能被占用）";

        var resetVk = HotkeyParser.ParseVirtualKey(_settings.GForceResetHotkey);
        if (resetVk == 0 || !RegisterHotKey(_hwnd, 3, ModNoRepeat, resetVk))
            HotkeyError = (HotkeyError is null ? "" : HotkeyError + "；") +
                          $"无法注册热键 {_settings.GForceResetHotkey}（可能被占用）";
    }

    public void RebindHotkeys()
    {
        if (_hwnd == IntPtr.Zero) return;

        UnregisterHotKey(_hwnd, 1);
        UnregisterHotKey(_hwnd, 2);
        UnregisterHotKey(_hwnd, 3);
        RegisterHotkeys();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _holdWatch?.Stop();
        _holdWatch = null;

        if (_hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, 1);
            UnregisterHotKey(_hwnd, 2);
            UnregisterHotKey(_hwnd, 3);
        }

        _source?.RemoveHook(WndProc);
        _source = null;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        HudService.Instance.InvalidateFrames();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (id == 1) ToggleHotkeyPressed?.Invoke();
            else if (id == 2)
            {
                if (!IsVisible || Opacity <= 0.01)
                {
                    handled = true;
                    return IntPtr.Zero;
                }

                if (_settings.EditModeTrigger.Equals("Toggle", StringComparison.OrdinalIgnoreCase))
                    EditHotkeyPressed?.Invoke();
                else
                    StartHoldWatch();
            }
            else if (id == 3)
            {
                GForceResetHotkeyPressed?.Invoke();
            }
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void StartHoldWatch()
    {
        if (IsEditing) return;

        _holdStartedAt = DateTime.UtcNow;

        if (_holdWatch is null)
        {
            _holdWatch = new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(60),
            };
            _holdWatch.Tick += (_, _) => WatchHold();
        }

        _holdWatch.Start();
    }

    private void WatchHold()
    {
        if (_editVk == 0 || !IsVisible || Opacity <= 0.01)
        {
            if (IsEditing) SetEditing(false);
            _holdWatch?.Stop();
            return;
        }

        var down = (GetAsyncKeyState((int)_editVk) & 0x8000) != 0;

        if (IsEditing)
        {
            if (!down)
            {
                SetEditing(false);
                _holdWatch?.Stop();
            }

            return;
        }

        if (!down)
        {
            _holdWatch?.Stop();
            return;
        }

        if (DateTime.UtcNow - _holdStartedAt >= TimeSpan.FromMilliseconds(350))
        {
            SetEditing(true);
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEditing) return;

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 拖动被取消
        }

        PositionChanged?.Invoke();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
