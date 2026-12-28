using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Data;
using System.Windows.Media.Imaging;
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

        _items = new BulkObservableCollection<TuningCard>();
        Items = _items;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is TuningCard card && MatchesFilter(card);
        ApplySort();
    }

    private readonly BulkObservableCollection<TuningCard> _items;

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

        RequestInitialViewportThumbnails();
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
            if (Set(ref _selectedCarFilter, value))
            {
                View.Refresh();
                RequestInitialViewportThumbnails();
            }
        }
    }

    private bool MatchesFilter(TuningCard card) =>
        (SelectedCarFilter?.Brand is null ||
         string.Equals(SelectedCarFilter.Brand, card.Brand, StringComparison.OrdinalIgnoreCase)) &&
        (string.IsNullOrWhiteSpace(SearchText) || card.SearchBlob.Contains(SearchText.ToLowerInvariant()));

    internal void RebuildCarFilters() => ApplyCarFilters(BuildCarFilters(Items), refreshView: true);

    private static List<CarFilterOption> BuildCarFilters(IReadOnlyList<TuningCard> cards)
    {
        var list = new List<CarFilterOption> { new(null, cards.Count) };
        foreach (var group in cards.GroupBy(i => i.Brand, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => string.Equals(g.Key, CarNameKey.UnknownBrand, StringComparison.Ordinal) ? 1 : 0)
                     .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(new CarFilterOption(group.First().Brand, group.Count()));
        }

        return list;
    }

    private void ApplyCarFilters(IReadOnlyList<CarFilterOption> filters, bool refreshView)
    {
        var previous = SelectedCarFilter?.Brand;

        CarFilters.Clear();
        foreach (var option in filters)
            CarFilters.Add(option);

        _selectedCarFilter = previous is null
            ? CarFilters[0]
            : CarFilters.FirstOrDefault(f => string.Equals(f.Brand, previous, StringComparison.OrdinalIgnoreCase)) ?? CarFilters[0];
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedCarFilter)));
        if (refreshView) View.Refresh();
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
                RequestInitialViewportThumbnails();
            }
        }
    }

    public bool HasSearchText => !string.IsNullOrEmpty(_searchText);

    public TuningCard? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value) && value is { Thumbnail: null })
                _viewportLoader?.Prioritize([value]);
        }
    }

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public bool IsLoaded => _loadedProfileKey is not null;

    private const int InitialPrefetchCount = 36;
    private const int SmallLibraryEagerThreshold = 60;

    public void Reset()
    {
        Interlocked.Increment(ref _loadGeneration);
        _viewportLoader?.Dispose();
        _viewportLoader = null;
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
        _viewportLoader?.Dispose();
        _viewportLoader = null;

        _loadedProfileKey = profile.Key;
        Status = "正在扫描调校…";

        var result = await Task.Run(() =>
        {
            var catalog = CarCatalog.LoadDefault(profile.Location.Game);
            var items = TuningLibrary.Scan(profile.Location, catalog);
            var cards = items.Select(item => new TuningCard(item)).ToList();
            var filters = BuildCarFilters(cards);
            return (catalog, cards, filters);
        });

        if (gen != _loadGeneration || _disposed) return;

        ApplyCarFilters(result.filters, refreshView: false);
        _items.ReplaceAll(result.cards);

        var mismatched = Items.Count(i => i.Mismatch);
        Status = $"调校 {Items.Count} 个 · 车表 {result.catalog.Count} 条" +
                 (mismatched > 0 ? $" · {mismatched} 个车号不一致" : string.Empty);

        Selected = View.Cast<TuningCard>().FirstOrDefault() ?? Items.FirstOrDefault();

        _viewportLoader = new ThumbnailViewportLoader<TuningCard>(
            card => card.Item.ThumbnailPath,
            card => card.Thumbnail as BitmapSource,
            (card, image) => card.Thumbnail = image,
            () => Selected,
            maxWidth: 360,
            diagnosticsTag: "ThumbnailBatchLoader.Tuning");

        RequestInitialViewportThumbnails();
    }

    private ThumbnailViewportLoader<TuningCard>? _viewportLoader;

    private void RequestInitialViewportThumbnails()
    {
        if (_viewportLoader is null) return;
        var count = Items.Count;
        if (count == 0) return;

        var last = count <= SmallLibraryEagerThreshold ? count - 1 : Math.Min(count - 1, InitialPrefetchCount - 1);
        RequestVisibleThumbnails(0, last);
    }

    public void RequestVisibleThumbnails(int firstIndex, int lastIndex)
    {
        var loader = _viewportLoader;
        if (loader is null || _disposed) return;

        var viewCards = View.Cast<TuningCard>().ToList();
        if (viewCards.Count == 0) return;

        var start = Math.Clamp(firstIndex, 0, viewCards.Count - 1);
        var end = Math.Clamp(lastIndex, start, viewCards.Count - 1);

        int fetchStart;
        int fetchEnd;
        if (viewCards.Count <= SmallLibraryEagerThreshold)
        {
            fetchStart = 0;
            fetchEnd = viewCards.Count - 1;
        }
        else
        {
            fetchStart = Math.Max(0, start - 6);
            fetchEnd = Math.Min(viewCards.Count - 1, end + 12);
        }

        var targets = new List<TuningCard>(fetchEnd - fetchStart + 2);
        if (Selected is { Thumbnail: null } selectedCard) targets.Add(selectedCard);
        for (var i = start; i <= end; i++) targets.Add(viewCards[i]);
        for (var i = end + 1; i <= fetchEnd; i++) targets.Add(viewCards[i]);
        for (var i = start - 1; i >= fetchStart; i--) targets.Add(viewCards[i]);

        var retainStart = Math.Max(0, start - 36);
        var retainEnd = Math.Min(viewCards.Count - 1, end + 36);
        var retainWindow = new List<TuningCard>(retainEnd - retainStart + 1);
        for (var i = retainStart; i <= retainEnd; i++) retainWindow.Add(viewCards[i]);

        loader.Prioritize(targets, retainWindow);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewportLoader?.Dispose();
        _viewportLoader = null;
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
