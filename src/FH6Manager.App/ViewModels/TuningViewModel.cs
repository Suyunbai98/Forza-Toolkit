using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Data;
using FH6Manager.App.Services;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Tuning;

namespace FH6Manager.App.ViewModels;

public sealed class TuningViewModel : INotifyPropertyChanged
{
    private string _searchText = string.Empty;
    private TuningCard? _selected;
    private string _status = "切换调校后加载…";
    private string? _loadedProfileKey;

    public TuningViewModel()
    {
        Items = new ObservableCollection<TuningCard>();
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is TuningCard card && MatchesFilter(card.Item.CarId, card.SearchBlob);
    }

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

    private bool MatchesFilter(int carId, string searchBlob) =>
        (SelectedCarFilter?.CarId is null || SelectedCarFilter.CarId == carId) &&
        (string.IsNullOrWhiteSpace(SearchText) || searchBlob.Contains(SearchText.ToLowerInvariant()));

    private void RebuildCarFilters()
    {
        var previous = SelectedCarFilter?.CarId;

        CarFilters.Clear();
        CarFilters.Add(new CarFilterOption(null, "全部车型", Items.Count));

        foreach (var group in Items.GroupBy(i => i.Item.CarId)
                     .OrderBy(g => g.First().Item.CarName ?? $"#{g.Key}", StringComparer.CurrentCulture))
        {
            CarFilters.Add(new CarFilterOption(group.Key,
                group.First().Item.CarName ?? $"Car #{group.Key}", group.Count()));
        }

        _selectedCarFilter = CarFilters.FirstOrDefault(f => f.CarId == previous) ?? CarFilters[0];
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
            if (Set(ref _searchText, value ?? string.Empty)) View.Refresh();
        }
    }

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
        _loadedProfileKey = null;
        Items.Clear();
        CarFilters.Clear();
        Selected = null;
        Status = "切换调校后加载…";
    }

    public async Task LoadAsync(SaveProfile profile)
    {
        if (_loadedProfileKey == profile.Key) return;
        _loadedProfileKey = profile.Key;
        Status = "正在扫描调校…";

        var result = await Task.Run(() =>
        {
            var catalog = CarCatalog.LoadDefault();
            var items = TuningLibrary.Scan(profile.Location, catalog);
            return (catalog, items);
        });

        Items.Clear();
        foreach (var item in result.items)
            Items.Add(new TuningCard(item, BuildHexPreview(item.DirectoryPath)));

        var mismatched = Items.Count(i => i.Mismatch);
        Status = $"调校 {Items.Count} 个 · 车表 {result.catalog.Count} 条" +
                 (mismatched > 0 ? $" · {mismatched} 个车号不一致" : string.Empty);

        Selected = Items.FirstOrDefault();
        RebuildCarFilters();
        await LoadThumbnailsAsync();
    }

    private async Task LoadThumbnailsAsync()
    {
        using var gate = new SemaphoreSlim(4);
        var tasks = Items.ToList().Select(async card =>
        {
            var path = card.Item.ThumbnailPath;
            if (path is null) return;

            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var image = await Task.Run(() => ThumbnailLoader.Load(path, 360)).ConfigureAwait(false);
                if (image is null) return;
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => card.Thumbnail = image);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    private static string BuildHexPreview(string directory)
    {
        try
        {
            var path = Path.Combine(directory, "Data");
            if (!File.Exists(path)) return string.Empty;

            var bytes = File.ReadAllBytes(path);
            var sb = new StringBuilder();
            var take = Math.Min(bytes.Length, 96);
            for (var i = 0; i < take; i++)
            {
                sb.Append(bytes[i].ToString("x2")).Append(i % 16 == 15 ? '\n' : ' ');
            }
            return sb.ToString().TrimEnd();
        }
        catch (Exception)
        {
            return string.Empty;
        }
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
