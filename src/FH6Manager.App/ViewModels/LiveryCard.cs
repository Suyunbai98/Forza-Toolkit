using System.ComponentModel;
using System.Windows.Media;
using FH6Manager.Core.Livery;

namespace FH6Manager.App.ViewModels;

public sealed class LiveryCard : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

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
    public string CarLabel => Item.CarLabel;
    public string CarModel => Item.CarModel ?? "-";
    public string DateText => Item.SortTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string SizeText => Item.PayloadBytes >= 1024 * 1024
        ? $"{Item.PayloadBytes / 1024.0 / 1024.0:0.00} MB"
        : $"{Item.PayloadBytes / 1024.0:0.0} KB";

    public string Description => string.IsNullOrWhiteSpace(Item.Description) ? "—" : Item.Description!;
    public string ContainerName => Item.ContainerName;
    public string DirectoryPath => Item.DirectoryPath;
    public string CarIdText => Item.CarId.ToString();
    public string ContainerCarIdText => Item.ContainerCarId.ToString();
    public string SectionText => $"{Item.SectionCount} 个 section · vlrc v{Item.PayloadVersion}";
    public bool Mismatch => Item.CarIdMismatch;

    public string MismatchText => Mismatch
        ? $"⚠ 目录车号 {Item.ContainerCarId} 与文件内 {Item.CarId} 不一致（以文件内为准）"
        : "车号与目录一致";

    public string SearchBlob => Item.SearchText;

    public string Tooltip => $"{Item.ContainerName}\n{Item.CarLabel}";

    public event PropertyChangedEventHandler? PropertyChanged;
}
