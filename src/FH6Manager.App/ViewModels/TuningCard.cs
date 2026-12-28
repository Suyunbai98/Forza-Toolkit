using System.ComponentModel;
using System.Windows.Media;
using FH6Manager.Core.Tuning;
using FH6Manager.App.Services;

namespace FH6Manager.App.ViewModels;

public sealed class TuningCard : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

    public TuningCard(TuningItem item) => Item = item;

    public TuningItem Item { get; }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasImage)));
        }
    }

    public bool HasImage => _thumbnail is not null;

    public string Title => Item.DisplayTitle;
    public string Author => string.IsNullOrWhiteSpace(Item.Author) ? "未知作者" : Item.Author!;
    public string CarSortKey => CarNameKey.StripYear(CarLabel);
    public string CarLabel => Item.CarLabel;
    public string Brand => CarNameKey.ExtractBrand(CarLabel);
    public string CarModel => Item.CarModel ?? "-";
    public string DateText => Item.SortTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public DateTimeOffset DownloadedAt => Item.DownloadedAt ?? Item.SortTime;
    public string DownloadText => DownloadedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string SizeText => $"{Item.PayloadBytes} B";
    public string ContainerName => Item.ContainerName;
    public string DirectoryPath => Item.DirectoryPath;
    public string CarIdText => Item.CarId.ToString();
    public string ContainerCarIdText => Item.ContainerCarId.ToString();
    public string VersionText => $"v{Item.DataVersion}.{Item.DataVariant}";
    public bool Mismatch => Item.CarIdMismatch;
    public string MismatchText => Mismatch
        ? $"⚠ 目录车号 {Item.ContainerCarId} 与文件内 {Item.CarId} 不一致（以文件内为准）"
        : "车号与目录一致";
    public bool HasDescription => !string.IsNullOrWhiteSpace(Item.Description);
    public string Description => string.IsNullOrWhiteSpace(Item.Description) ? "—" : Item.Description!;
    public string SearchBlob => Item.SearchText;
    public string Tooltip => $"{Item.ContainerName}\n{Item.CarLabel}";

    public event PropertyChangedEventHandler? PropertyChanged;
}
