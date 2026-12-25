using System.Windows.Threading;

namespace FH6Manager.App.Hud;

/// <summary>主/副悬浮窗的创建、显示状态、位置与置顶管理。</summary>
public interface IHudWindowManager
{
    HudWindow? Main { get; }
    GForceWindow? GForce { get; }
    TireWindow? Tire { get; }
    SuspensionWindow? Suspension { get; }
    bool HasAnyWindow { get; }

    event Action? StateChanged;

    void ShowMain();
    void CloseMain();
    void ShowGForce();
    void CloseGForce();
    void ShowTire();
    void CloseTire();
    void ShowSuspension();
    void CloseSuspension();
    void CloseAll();

    void ApplySettings();
    void EnsureTopmost();
    void StartTopmostWatch();
    void StopTopmostWatch();

    void ToggleMainVisibility();
    void ToggleMainEditing();
    void ToggleGForceEditing();
    void SetSecondaryEditing(bool editing);

    void SaveMainPosition();
    void ResetMainPosition();
    void SaveGForcePosition();
    void ResetGForcePosition();
    void SaveTirePosition();
    void ResetTirePosition();
    void SaveSuspensionPosition();
    void ResetSuspensionPosition();

    void ApplyPresetPosition();
}

public sealed class HudWindowManager : IHudWindowManager
{
    private readonly Func<HudSettings> _settings;
    private readonly Action _save;
    private readonly Action _resetGForcePeak;
    private DispatcherTimer? _topmostTimer;
    private bool _userHidden;

    public HudWindowManager(Func<HudSettings> settings, Action save, Action resetGForcePeak)
    {
        _settings = settings;
        _save = save;
        _resetGForcePeak = resetGForcePeak;
    }

    public HudWindow? Main { get; private set; }

    public GForceWindow? GForce { get; private set; }

    public TireWindow? Tire { get; private set; }

    public SuspensionWindow? Suspension { get; private set; }

    public bool HasAnyWindow => Main is not null || GForce is not null || Tire is not null || Suspension is not null;

    public event Action? StateChanged;

    private HudSettings Settings => _settings();

    public void ShowMain()
    {
        if (Main is not null) return;

        _userHidden = false;
        var window = new HudWindow(Settings);
        window.ToggleHotkeyPressed += ToggleMainVisibility;
        window.EditHotkeyPressed += ToggleMainEditing;
        window.PositionChanged += SaveMainPosition;
        window.EditStateChanged += SetSecondaryEditing;
        window.GForceResetHotkeyPressed += _resetGForcePeak;

        Main = window;
        window.Show();
        window.EnsureTopmost();
        StateChanged?.Invoke();
    }

    public void CloseMain()
    {
        if (Main is null) return;

        Main.ToggleHotkeyPressed -= ToggleMainVisibility;
        Main.EditHotkeyPressed -= ToggleMainEditing;
        Main.PositionChanged -= SaveMainPosition;
        Main.EditStateChanged -= SetSecondaryEditing;
        Main.GForceResetHotkeyPressed -= _resetGForcePeak;
        Main.Close();
        Main = null;
        StateChanged?.Invoke();
    }

    public void ShowGForce()
    {
        if (GForce is not null || Main is null) return;

        var window = new GForceWindow(Settings.GForce);
        window.PositionChanged += SaveGForcePosition;

        GForce = window;
        if (!_userHidden)
        {
            window.Show();
            window.EnsureTopmost();
        }
        StateChanged?.Invoke();
    }

    public void CloseGForce()
    {
        if (GForce is null) return;

        GForce.PositionChanged -= SaveGForcePosition;
        GForce.Close();
        GForce = null;
        StateChanged?.Invoke();
    }

    public void ShowTire()
    {
        if (Tire is not null || Main is null) return;

        var window = new TireWindow(Settings.Tire);
        window.PositionChanged += SaveTirePosition;

        Tire = window;
        if (!_userHidden)
        {
            window.Show();
            window.EnsureTopmost();
        }
        StateChanged?.Invoke();
    }

    public void CloseTire()
    {
        if (Tire is null) return;

        Tire.PositionChanged -= SaveTirePosition;
        Tire.Close();
        Tire = null;
        StateChanged?.Invoke();
    }

    public void ShowSuspension()
    {
        if (Suspension is not null || Main is null) return;

        var window = new SuspensionWindow(Settings.Suspension);
        window.PositionChanged += SaveSuspensionPosition;

        Suspension = window;
        if (!_userHidden)
        {
            window.Show();
            window.EnsureTopmost();
        }
        StateChanged?.Invoke();
    }

    public void CloseSuspension()
    {
        if (Suspension is null) return;

        Suspension.PositionChanged -= SaveSuspensionPosition;
        Suspension.Close();
        Suspension = null;
        StateChanged?.Invoke();
    }

    public void CloseAll()
    {
        _userHidden = false;
        CloseMain();
        CloseGForce();
        CloseTire();
        CloseSuspension();
    }

    public void ApplySettings()
    {
        Main?.ApplySettings();
        Main?.RebindHotkeys();

        if (Main is not null)
        {
            if (Settings.GForce.Enabled && GForce is null) ShowGForce();
            else if (!Settings.GForce.Enabled && GForce is not null) CloseGForce();

            if (Settings.Tire.Enabled && Tire is null) ShowTire();
            else if (!Settings.Tire.Enabled && Tire is not null) CloseTire();

            if (Settings.Suspension.Enabled && Suspension is null) ShowSuspension();
            else if (!Settings.Suspension.Enabled && Suspension is not null) CloseSuspension();
        }

        GForce?.ApplySettings();
        Tire?.ApplySettings();
        Suspension?.ApplySettings();
        EnsureTopmost();
    }

    public void EnsureTopmost()
    {
        if (_userHidden) return;
        Main?.EnsureTopmost();
        GForce?.EnsureTopmost();
        Tire?.EnsureTopmost();
        Suspension?.EnsureTopmost();
    }

    public void StartTopmostWatch()
    {
        if (_topmostTimer is not null) return;

        _topmostTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _topmostTimer.Tick += (_, _) => EnsureTopmost();
        _topmostTimer.Start();
    }

    public void StopTopmostWatch()
    {
        _topmostTimer?.Stop();
        _topmostTimer = null;
    }

    public void ToggleMainVisibility()
    {
        if (Main is null) return;

        if (!_userHidden)
        {
            _userHidden = true;
            if (Main.IsEditing) Main.SetEditing(false);
            Main.Hide();
            GForce?.Hide();
            Tire?.Hide();
            Suspension?.Hide();
        }
        else
        {
            _userHidden = false;
            Main.Show();
            GForce?.Show();
            Tire?.Show();
            Suspension?.Show();
            EnsureTopmost();
        }
    }

    public void ToggleMainEditing()
    {
        if (Main is null || !Main.IsVisible || Main.Opacity <= 0.01) return;
        Main.SetEditing(!Main.IsEditing);
    }

    public void ToggleGForceEditing()
    {
        if (GForce is null || !GForce.IsVisible || GForce.Opacity <= 0.01) return;
        GForce.SetEditing(!GForce.IsEditing);
    }

    public void SetSecondaryEditing(bool editing)
    {
        GForce?.SetEditing(editing);
        Tire?.SetEditing(editing);
        Suspension?.SetEditing(editing);
    }

    public void SaveMainPosition()
    {
        if (Main is null) return;

        Settings.Current.X = Main.Left;
        Settings.Current.Y = Main.Top;
        _save();
    }

    public void ResetMainPosition()
    {
        Main?.ResetPosition();
        SaveMainPosition();
    }

    public void SaveGForcePosition()
    {
        if (GForce is null) return;

        Settings.GForce.X = GForce.Left;
        Settings.GForce.Y = GForce.Top;
        _save();
    }

    public void ResetGForcePosition()
    {
        GForce?.ResetPosition();
        SaveGForcePosition();
    }

    public void SaveTirePosition()
    {
        if (Tire is null) return;

        Settings.Tire.X = Tire.Left;
        Settings.Tire.Y = Tire.Top;
        _save();
    }

    public void ResetTirePosition()
    {
        Tire?.ResetPosition();
        SaveTirePosition();
    }

    public void SaveSuspensionPosition()
    {
        if (Suspension is null) return;

        Settings.Suspension.X = Suspension.Left;
        Settings.Suspension.Y = Suspension.Top;
        _save();
    }

    public void ResetSuspensionPosition()
    {
        Suspension?.ResetPosition();
        SaveSuspensionPosition();
    }

    public void ApplyPresetPosition() => Main?.ApplyPresetPosition();
}
