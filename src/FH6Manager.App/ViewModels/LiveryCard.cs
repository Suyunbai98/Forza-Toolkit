using System.ComponentModel;
using System.Windows.Media;
using FH6Manager.Core.Livery;
using FH6Manager.App.Services;

namespace FH6Manager.App.ViewModels;

public sealed class LiveryCard : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private bool? _isApplied;
    private bool _compactBadges;
    private int _gameOrderIndex = int.MaxValue;
    private string _gamePositionText = string.Empty;
    private string _navigationPathText = string.Empty;
    private string _gamePositionDetail = string.Empty;
    private string _gamePathDetail = string.Empty;

    public LiveryCard(LiveryItem item) => Item = item;

    public LiveryItem Item { get; }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    public string Title => Item.DisplayTitle;
    public string Author => string.IsNullOrWhiteSpace(Item.Author) ? "未知作者" : Item.Author!;
    public string CarSortKey => CarNameKey.StripYear(CarLabel);
    public string CarLabel => Item.CarLabel;
    public string Brand => CarNameKey.ExtractBrand(CarLabel);
    public string CarModel => Item.CarModel ?? "-";
    public string DateText => Item.SortTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public DateTimeOffset DownloadedAt => Item.DownloadedAt ?? Item.SortTime;
    public string DownloadText => DownloadedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string LayerText => Item.LayerCount is { } layers ? $"{layers} 层" : "未知";
    public string SizeText => Item.PayloadBytes >= 1024 * 1024
        ? $"{Item.PayloadBytes / 1024.0 / 1024.0:0.00} MB"
        : $"{Item.PayloadBytes / 1024.0:0.0} KB";

    public bool HasDescription => !string.IsNullOrWhiteSpace(Item.Description);
    public string Description => string.IsNullOrWhiteSpace(Item.Description) ? "—" : Item.Description!;
    public string ContainerName => Item.ContainerName;
    public string DirectoryPath => Item.DirectoryPath;
    public string CarIdText => Item.CarId.ToString();
    public string ContainerCarIdText => Item.ContainerCarId.ToString();
    public bool Mismatch => Item.CarIdMismatch;

    public string MismatchText => Mismatch
        ? $"⚠ 目录车号 {Item.ContainerCarId} 与文件内 {Item.CarId} 不一致（以文件内为准）"
        : "车号与目录一致";

    public string SearchBlob => Item.SearchText;

    /// <summary>null = 待检测（.manifest 不可用或缺少 Token），false = 未喷涂，true = 已喷涂在车上。</summary>
    public bool? IsApplied
    {
        get => _isApplied;
        set
        {
            if (_isApplied == value) return;
            _isApplied = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsApplied)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowAppliedBadge)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowCompactAppliedStyle)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowSeparateAppliedBadge)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AppliedStateText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tooltip)));
        }
    }

    public bool CompactBadges
    {
        get => _compactBadges;
        set
        {
            if (_compactBadges == value) return;
            _compactBadges = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompactBadges)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowCompactAppliedStyle)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowSeparateAppliedBadge)));
        }
    }

    public bool ShowAppliedBadge => IsApplied == true;
    public bool ShowCompactAppliedStyle => IsApplied == true && _compactBadges;
    public bool ShowSeparateAppliedBadge => IsApplied == true && !_compactBadges;
    public string AppliedStateText => IsApplied switch { true => "已喷涂在车上", false => "未喷涂", _ => "待检测" };

    public int GameOrderIndex => _gameOrderIndex;
    public string GamePositionText => _gamePositionText;
    public string NavigationPathText => _navigationPathText;
    public string GamePositionDetail => _gamePositionDetail;
    public string GamePathDetail => _gamePathDetail;
    public bool HasGamePosition => _gamePositionText.Length > 0;

    public void SetGameSlot(InGameLiverySlot slot)
    {
        var plan = InGameLiveryLayout.PlanFromOrigin(slot);
        _gameOrderIndex = slot.Index;
        _gamePositionText = slot.PositionLabel;
        _navigationPathText = plan.FormatPath();
        _gamePositionDetail = $"{slot.PositionLabel}（共 {slot.TotalColumns} 列）";
        _gamePathDetail = _navigationPathText;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GameOrderIndex)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GamePositionText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NavigationPathText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GamePositionDetail)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GamePathDetail)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasGamePosition)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tooltip)));
    }

    public string Tooltip => $"{Item.ContainerName}\n{Item.CarLabel}" +
                             (HasGamePosition
                                 ? $"\n游戏内位置：{_gamePositionDetail}\n按键路径：{_navigationPathText}"
                                 : string.Empty) +
                             $"\n喷涂状态：{AppliedStateText}";

    public event PropertyChangedEventHandler? PropertyChanged;
}
