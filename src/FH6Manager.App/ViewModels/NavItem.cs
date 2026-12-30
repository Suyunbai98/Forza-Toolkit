using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FH6Manager.App.ViewModels;

public sealed class NavItem : INotifyPropertyChanged
{
    private bool _hasBadge;
    private string? _badgeToolTip;

    public NavItem(string key, string title, string subtitle, string glyph)
    {
        Key = key;
        Title = title;
        Subtitle = subtitle;
        Glyph = glyph;
    }

    public string Key { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string Glyph { get; }

    public bool HasBadge
    {
        get => _hasBadge;
        set
        {
            if (_hasBadge == value) return;
            _hasBadge = value;
            OnPropertyChanged();
        }
    }

    public string? BadgeToolTip
    {
        get => _badgeToolTip;
        set
        {
            if (string.Equals(_badgeToolTip, value, StringComparison.Ordinal)) return;
            _badgeToolTip = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
