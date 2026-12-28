using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Data;
using FH6Manager.App.Services;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Tuning;

namespace FH6Manager.App.ViewModels;

public sealed class TuningViewModel : INotifyPropertyChanged, IDisposable
{
    private string _searchText = string.Empty;
    private TuningCard? _selected;
    private string _status = "切换调校后加载…";
    private string? _loadedProfileKey;
    private int _loadGeneration;
    private bool _disposed;

    public TuningViewModel()
    {
        SortOptions =
        [
            new SortOption("车型（默认）", nameof(TuningCard.CarSortKey), ListSortDirection.Ascending),
            new SortOption("下载时间（新→旧）", nameof(TuningCard.DownloadedAt), ListSortDirection.Descending),
            new SortOption("下载时间（旧→新）", nameof(TuningCard.DownloadedAt), ListSortDirection.Ascending),
            new SortOption("标题", nameof(TuningCard.Title), ListSortDirection.Ascending),
            new SortOption("作者", nameof(TuningCard.Author), ListSortDirection.Ascending),
        ];
        _selectedSort = SortOptions[0];

        Items = new ObservableCollection<TuningCard>();
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is TuningCard card && MatchesFilter(card);
        ApplySort();
    }

    public IReadOnlyList<SortOption> SortOptions { get; }

    private SortOption _selectedSort;

    public SortOption SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (Set(ref _selectedSort, value)) ApplySort();
        }
    }

    private void ApplySort()
    {
        if (_selectedSort is null) return;

        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            View.SortDescriptions.Add(new SortDescription(_selectedSort.Property, _selectedSort.Direction));
        }
    }

    private double _zoomPercent = 85;

    public double ZoomPercent
    {
        get => _zoomPercent;
        set
        {
            var clamped = Math.Clamp(value, 25, 150);
            if (Math.Abs(_zoomPercent - clamped) < 0.01) return;
            _zoomPercent = clamped;
            ZoomTransform.ScaleX = ZoomTransform.ScaleY = ZoomScale;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ZoomPercent)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ZoomScale)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ZoomText)));
        }
    }

    public System.Windows.Media.ScaleTransform ZoomTransform { get; } = new(0.85, 0.85);

    public double ZoomScale => _zoomPercent / 100.0;
    public string ZoomText => $"{_zoomPercent:0}%";

    public ObservableCollection<CarFilterOption> CarFilters { get; } = [];

    private CarFilterOption? _selectedCarFilter;

    public CarFilterOption? SelectedCarFilter
    {
        get => _selectedCarFilter;
        set
        {
            if (Set(ref _selectedCarFilter, value)) View.Refresh();
        }
    }

    private bool MatchesFilter(TuningCard card) =>
        (SelectedCarFilter?.Brand is null ||
         string.Equals(SelectedCarFilter.Brand, card.Brand, StringComparison.OrdinalIgnoreCase)) &&
        (string.IsNullOrWhiteSpace(SearchText) || card.SearchBlob.Contains(SearchText.ToLowerInvariant()));

    internal void RebuildCarFilters()
    {
        var previous = SelectedCarFilter?.Brand;

        CarFilters.Clear();
        CarFilters.Add(new CarFilterOption(null, Items.Count));

        foreach (var group in Items.GroupBy(i => i.Brand, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => string.Equals(g.Key, CarNameKey.UnknownBrand, StringComparison.Ordinal) ? 1 : 0)
                     .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            CarFilters.Add(new CarFilterOption(group.First().Brand, group.Count()));
        }

        _selectedCarFilter = previous is null
            ? CarFilters[0]
            : CarFilters.FirstOrDefault(f => string.Equals(f.Brand, previous, StringComparison.OrdinalIgnoreCase)) ?? CarFilters[0];
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedCarFilter)));
        View.Refresh();
    }

    public ObservableCollection<TuningCard> Items { get; }
    public ICollectionView View { get; }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value ?? string.Empty))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSearchText)));
                View.Refresh();
            }
        }
    }

    public bool HasSearchText => !string.IsNullOrEmpty(_searchText);

    public TuningCard? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public bool IsLoaded => _loadedProfileKey is not null;

    public void Reset()
    {
        Interlocked.Increment(ref _loadGeneration);
        _thumbnailCts?.Cancel();
        _loadedProfileKey = null;
        Items.Clear();
        CarFilters.Clear();
        Selected = null;
        Status = "切换调校后加载…";
    }

    public async Task LoadAsync(SaveProfile profile)
    {
        if (_loadedProfileKey == profile.Key) return;
        var gen = Interlocked.Increment(ref _loadGeneration);
        _thumbnailCts?.Cancel();

        _loadedProfileKey = profile.Key;
        Status = "正在扫描调校…";

        var result = await Task.Run(() =>
        {
            var catalog = CarCatalog.LoadDefault(profile.Location.Game);
            var items = TuningLibrary.Scan(profile.Location, catalog);
            return (catalog, items);
        });

        if (gen != _loadGeneration || _disposed) return;

        Items.Clear();
        foreach (var item in result.items)
            Items.Add(new TuningCard(item));

        var mismatched = Items.Count(i => i.Mismatch);
        Status = $"调校 {Items.Count} 个 · 车表 {result.catalog.Count} 条" +
                 (mismatched > 0 ? $" · {mismatched} 个车号不一致" : string.Empty);

        Selected = Items.FirstOrDefault();
        RebuildCarFilters();

        _thumbnailCts?.Dispose();
        _thumbnailCts = new CancellationTokenSource();
        _ = LoadThumbnailsAsync(_thumbnailCts.Token);
    }

    private CancellationTokenSource? _thumbnailCts;

    private Task LoadThumbnailsAsync(CancellationToken token) =>
        ThumbnailBatchLoader.LoadAllAsync(
            Items.ToList(),
            card => card.Item.ThumbnailPath,
            (card, image) => card.Thumbnail = image,
            maxWidth: 360,
            token);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _thumbnailCts?.Cancel(); } catch { /* 忽略 */ }
        _thumbnailCts?.Dispose();
        _thumbnailCts = null;
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
