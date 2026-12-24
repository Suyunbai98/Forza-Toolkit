using System.ComponentModel;
using System.Windows.Media;
using FH6Manager.Core.Livery;

namespace FH6Manager.App.ViewModels;

public sealed class ImportPreviewItem : INotifyPropertyChanged
{
    private ImageSource? _image;
    private bool _isSelected = true;

    public ImportPreviewItem(LiveryPackage package, string? carName, string? carModel,
        bool willOverwrite = false, bool isDuplicateInBatch = false)
    {
        Package = package;
        CarName = carName ?? $"Car #{package.CarId}";
        CarModel = carModel ?? "-";
        WillOverwrite = willOverwrite;
        IsDuplicateInBatch = isDuplicateInBatch;
    }

    public LiveryPackage Package { get; }
    public string CarName { get; }
    public string CarModel { get; }
    public bool WillOverwrite { get; }
    public bool IsDuplicateInBatch { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public ImageSource? Image
    {
        get => _image;
        set
        {
            _image = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }

    public string Title => Package.DisplayTitle;
    public string Author => string.IsNullOrWhiteSpace(Package.Author) ? "未知作者" : Package.Author!;
    public string FolderName => Package.FolderName;
    public string SourceText => string.Equals(Package.EntryPrefix, Package.FolderName, StringComparison.OrdinalIgnoreCase)
        ? "来源：" + Package.DisplaySource
        : $"来源：{Package.DisplaySource} · {Package.EntryPrefix}";
    public string CarIdText => Package.CarIdMismatch
        ? $"车号 {Package.CarId}（目录 {Package.ContainerCarId}）"
        : $"车号 {Package.CarId}";
    public string SizeText => Package.PayloadBytes >= 1024 * 1024
        ? $"{Package.PayloadBytes / 1024.0 / 1024.0:0.00} MB"
        : $"{Package.PayloadBytes / 1024.0:0.0} KB";
    public string FileCountText => $"{Package.Files.Count} 个文件";

    public event PropertyChangedEventHandler? PropertyChanged;
}
