using System.Windows;
using FH6Manager.App.Services;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;

namespace FH6Manager.App;

public partial class ImportPreviewWindow : Window
{
    private readonly List<ImportPreviewItem> _items;
    private readonly CancellationTokenSource _thumbCts = new();

    public ImportPreviewWindow(IReadOnlyList<LiveryPackage> packages, IReadOnlyList<string> errors, CarCatalog catalog)
    {
        InitializeComponent();

        Closed += (_, _) =>
        {
            _thumbCts.Cancel();
            _thumbCts.Dispose();
        };

        _items = packages.Select(p =>
        {
            catalog.TryGet(p.CarId, out var car);
            return new ImportPreviewItem(p, car?.Name, car?.Model);
        }).ToList();

        ItemsList.ItemsSource = _items;

        var ok = _items.Count;
        SummaryText.Text = errors.Count == 0
            ? $"已读取 {ok} 个涂装，可全部导入。"
            : $"已读取 {ok} 个涂装；另有 {errors.Count} 个文件读取失败（见下方红框），其余可正常导入。";

        if (errors.Count > 0)
        {
            ErrorPanel.Visibility = Visibility.Visible;
            ErrorText.Text = string.Join("\n", errors.Take(12)) +
                             (errors.Count > 12 ? $"\n… 另外 {errors.Count - 12} 个" : string.Empty);
        }

        ConfirmButton.Content = ok > 1 ? $"导入 {ok} 个" : "导入";

        Loaded += async (_, _) =>
        {
            var token = _thumbCts.Token;
            foreach (var item in _items)
            {
                if (token.IsCancellationRequested) break;
                var bytes = item.Package.ThumbnailBytes;
                if (bytes is null) continue;
                var image = await Task.Run(() => ThumbnailLoader.LoadBytes(bytes, 320));
                if (token.IsCancellationRequested) break;
                item.Image = image;
            }
        };
    }

    public IReadOnlyList<ImportPreviewItem> Items => _items;

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
