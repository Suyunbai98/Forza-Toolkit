using System.Collections.ObjectModel;
using System.IO;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using FH6Manager.App.Services;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;

namespace FH6Manager.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private string _searchText = string.Empty;
    private LiveryCard? _selected;
    private string _status = "正在扫描存档…";
    private bool _busy;

    public MainViewModel()
    {
        Items = new ObservableCollection<LiveryCard>();
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is LiveryCard card &&
                           (string.IsNullOrWhiteSpace(SearchText) || card.SearchBlob.Contains(SearchText.ToLowerInvariant()));
    }

    public ObservableCollection<LiveryCard> Items { get; }
    public ICollectionView View { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value ?? string.Empty)) View.Refresh();
        }
    }

    public LiveryCard? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public bool Busy
    {
        get => _busy;
        set => Set(ref _busy, value);
    }

    private string _saveRoot = "-";
    private int _carCatalogCount;

    public string SaveRoot
    {
        get => _saveRoot;
        private set => Set(ref _saveRoot, value);
    }

    public int CarCatalogCount
    {
        get => _carCatalogCount;
        private set => Set(ref _carCatalogCount, value);
    }

    public async Task LoadAsync(string? rootOverride = null)
    {
        Busy = true;
        Status = "正在扫描存档…";

        var result = await Task.Run(() =>
        {
            SaveLocation? location;
            if (!string.IsNullOrWhiteSpace(rootOverride) && Directory.Exists(rootOverride))
            {
                location = new SaveLocation
                {
                    ContainersRoot = Path.GetFullPath(rootOverride),
                    PgsUserRoot = Directory.GetParent(rootOverride!)?.FullName ?? rootOverride!,
                    CurrentLink = Directory.GetParent(rootOverride!)?.FullName ?? rootOverride!,
                    VersionFolder = "manual",
                };
            }
            else
            {
                location = SaveLocator.DiscoverDefault();
            }

            if (location is null) return new LoadResult(null, CarCatalog.Empty, []);

            var catalog = CarCatalog.LoadDefault();
            return new LoadResult(location, catalog, LiveryLibrary.Scan(location, catalog));
        });

        Items.Clear();
        Selected = null;

        if (result.Location is null)
        {
            Busy = false;
            Status = "未找到 FH6 存档，请确认游戏已运行过";
            return;
        }

        SaveRoot = result.Location.ContainersRoot;
        CarCatalogCount = result.Catalog.Count;

        foreach (var item in result.Liveries)
            Items.Add(new LiveryCard(item));

        var mismatched = Items.Count(i => i.Mismatch);
        Status = $"涂装 {Items.Count} 个 · 车表 {CarCatalogCount} 条 · 存档 {result.Location.VersionFolder}" +
                 (mismatched > 0 ? $" · {mismatched} 个车号不一致" : string.Empty);

        Selected = Items.FirstOrDefault();
        Busy = false;

        await LoadThumbnailsAsync();
    }

    private async Task LoadThumbnailsAsync()
    {
        foreach (var card in Items.ToList())
        {
            var path = card.Item.ThumbnailPath;
            if (path is null) continue;
            card.Thumbnail = await Task.Run(() => ThumbnailLoader.Load(path));
        }
    }

    private sealed record LoadResult(SaveLocation? Location, CarCatalog Catalog, IReadOnlyList<LiveryItem> Liveries);

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
