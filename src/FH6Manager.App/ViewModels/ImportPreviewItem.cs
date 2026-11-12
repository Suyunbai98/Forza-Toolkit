using System.ComponentModel;
using System.Windows.Media;
using FH6Manager.Core.Livery;

namespace FH6Manager.App.ViewModels;

public sealed class ImportPreviewItem : INotifyPropertyChanged
{
    private ImageSource? _image;

    public ImportPreviewItem(LiveryPackage package, string? carName, string? carModel)
    {
        Package = package;
        CarName = carName ?? $"Car #{package.CarId}";
        CarModel = carModel ?? "-";
    }

    public LiveryPackage Package { get; }
    public string CarName { get; }
    public string CarModel { get; }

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
    public string CarIdText => Package.CarIdMismatch
        ? $"车号 {Package.CarId}（目录 {Package.ContainerCarId}）"
        : $"车号 {Package.CarId}";
    public string SizeText => Package.PayloadBytes >= 1024 * 1024
        ? $"{Package.PayloadBytes / 1024.0 / 1024.0:0.00} MB"
        : $"{Package.PayloadBytes / 1024.0:0.0} KB";
    public string FileCountText => $"{Package.Files.Count} 个文件";

    public event PropertyChangedEventHandler? PropertyChanged;
}
