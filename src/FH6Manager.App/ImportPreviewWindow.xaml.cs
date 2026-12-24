using System.IO;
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

    public ImportPreviewWindow(IReadOnlyList<LiveryPackage> packages, IReadOnlyList<string> errors, CarCatalog catalog,
        string? containersRoot = null)
    {
        InitializeComponent();

        Closed += (_, _) =>
        {
            _thumbCts.Cancel();
            _thumbCts.Dispose();
        };

        _items = ImportPreviewBuilder.Build(packages, catalog, containersRoot);

        foreach (var item in _items)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ImportPreviewItem.IsSelected)) UpdateSelectionSummary();
            };
        }

        ItemsList.ItemsSource = _items;

        var ok = _items.Count;
        var overwriteCount = _items.Count(i => i.WillOverwrite);
        var duplicateCount = _items.Count(i => i.IsDuplicateInBatch);
        var summary = errors.Count == 0
            ? $"已读取 {ok} 个涂装，可全部导入。"
            : $"已读取 {ok} 个涂装；另有 {errors.Count} 个文件读取失败（见下方红框），其余可正常导入。";
        if (overwriteCount > 0) summary += $" 其中 {overwriteCount} 个将覆盖已有涂装。";
        if (duplicateCount > 0) summary += $" 同批次有 {duplicateCount} 条重复涂装目录，已默认每组仅勾选第一项。";
        SummaryText.Text = summary;

        if (errors.Count > 0)
        {
            ErrorPanel.Visibility = Visibility.Visible;
            ErrorText.Text = string.Join("\n", errors.Take(12)) +
                             (errors.Count > 12 ? $"\n… 另外 {errors.Count - 12} 个" : string.Empty);
        }

        UpdateSelectionSummary();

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

    private void UpdateSelectionSummary()
    {
        var selected = _items.Count(i => i.IsSelected);
        var overwrite = _items.Count(i => i.IsSelected && i.WillOverwrite);

        ConfirmButton.IsEnabled = selected > 0;
        ConfirmButton.Content = selected == 0
            ? "导入"
            : overwrite > 0 ? $"导入 {selected} 个（将覆盖 {overwrite} 个）" : $"导入 {selected} 个";

        HintText.Text = selected == 0
            ? "请至少勾选一个要导入的涂装。"
            : overwrite > 0
                ? $"已选择 {selected} 个；其中 {overwrite} 个将覆盖已有涂装。"
                : $"已选择 {selected} 个；导入会写入当前存档目录。";
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (_items.Count(i => i.IsSelected) == 0) return;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
