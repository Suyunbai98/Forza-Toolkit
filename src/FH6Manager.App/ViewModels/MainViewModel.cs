using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Data;
using FH6Manager.App.Services;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;

namespace FH6Manager.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private string _searchText = string.Empty;
    private LiveryCard? _selected;
    private SaveProfile? _selectedProfile;
    private string _status = "正在扫描存档…";
    private bool _busy;
    private bool _suppressReload;

    public MainViewModel()
    {
        SortOptions =
        [
            new SortOption("车型（默认）", nameof(LiveryCard.CarSortKey), ListSortDirection.Ascending),
            new SortOption("下载时间（新→旧）", nameof(LiveryCard.DownloadedAt), ListSortDirection.Descending),
            new SortOption("下载时间（旧→新）", nameof(LiveryCard.DownloadedAt), ListSortDirection.Ascending),
            new SortOption("标题", nameof(LiveryCard.Title), ListSortDirection.Ascending),
            new SortOption("作者", nameof(LiveryCard.Author), ListSortDirection.Ascending),
            new SortOption("游戏内顺序", nameof(LiveryCard.GameOrderIndex), ListSortDirection.Ascending),
        ];
        _selectedSort = SortOptions[0];
        _selectedNav = NavItems[0];

        Items = new ObservableCollection<LiveryCard>();
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is LiveryCard card && MatchesFilter(card);
        ApplySort();
    }

    public TuningViewModel Tuning { get; } = new();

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

    private CarFilterOption? _selectedCarFilter;

    public CarFilterOption? SelectedCarFilter
    {
        get => _selectedCarFilter;
        set
        {
            if (Set(ref _selectedCarFilter, value)) View.Refresh();
        }
    }

    public ObservableCollection<LiveryCard> Items { get; }
    public ObservableCollection<SaveProfile> Profiles { get; } = [];
    public ICollectionView View { get; }

    // ---- 游戏内网格位置 ----
    public InGameLiveryLayout? GameLayout { get; private set; }

    /// <summary>按当前设置重建每张卡片的游戏内位置/最短路径，并刷新"游戏内顺序"排序与位置角标。</summary>
    public void ApplyInGameLayout()
    {
        var timing = SettingsStore.Current.InGame.Snapshot();
        var layout = InGameLiveryLayout.Build(Items.Select(c => c.Item), timing.Rows, timing.ServerLiveriesOffset);
        GameLayout = layout;
        foreach (var card in Items)
        {
            if (layout.TryGetSlot(card.Item.ContainerName, out var slot))
                card.SetGameSlot(slot);
        }

        View.Refresh();
    }

    // ---- 已喷涂检测（.manifest 三态）----
    public IReadOnlyList<string> AppliedFilterOptions { get; } = ["全部", "仅已喷涂", "仅未喷涂"];

    private int _selectedAppliedFilterIndex;
    public int SelectedAppliedFilterIndex
    {
        get => _selectedAppliedFilterIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (!CanFilterApplied && clamped != 0) clamped = 0;
            if (Set(ref _selectedAppliedFilterIndex, clamped)) View.Refresh();
        }
    }

    private bool _canFilterApplied;
    public bool CanFilterApplied
    {
        get => _canFilterApplied;
        private set => Set(ref _canFilterApplied, value);
    }

    private string _appliedSummary = "喷涂状态：待检测";
    public string AppliedSummary
    {
        get => _appliedSummary;
        private set => Set(ref _appliedSummary, value);
    }

    private System.Windows.Threading.DispatcherTimer? _manifestTimer;
    private bool _appliedRefreshing;
    private string? _manifestPath;
    private (long Length, long Ticks)? _manifestSignature;
    private bool _manifestAvailable;

    private sealed record AppliedSnapshot(
        bool Available, HashSet<string> Tokens, string? Path, (long Length, long Ticks)? Signature);

    private static (string? Path, (long Length, long Ticks)? Signature) ProbeManifest()
    {
        var path = ThumbnailCacheManifest.FindManifestPath();
        if (path is null) return (null, null);
        try
        {
            var info = new FileInfo(path);
            return (path, (info.Length, info.LastWriteTimeUtc.Ticks));
        }
        catch (Exception)
        {
            return (path, null);
        }
    }

    /// <summary>读取 .manifest 并按三态更新卡片（成功命中 true / 未命中 false / 不可用 null）。</summary>
    public async Task RefreshAppliedStateAsync(bool force = false)
    {
        if (_appliedRefreshing) return;
        _appliedRefreshing = true;

        try
        {
            // 先只读 (Length, LastWriteTimeUtc) 轻量签名；未变化时不重读/重解析整个 manifest。
            var probe = await Task.Run(ProbeManifest);
            if (!force && probe.Path == _manifestPath && probe.Signature == _manifestSignature)
                return;

            AppliedSnapshot snapshot;
            if (probe.Path is null)
            {
                snapshot = new AppliedSnapshot(false, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, probe.Signature);
            }
            else
            {
                var result = await Task.Run(() => ThumbnailCacheManifest.LoadApplied(probe.Path));
                snapshot = new AppliedSnapshot(
                    result.Available,
                    new HashSet<string>(result.AppliedTokens, StringComparer.OrdinalIgnoreCase),
                    probe.Path,
                    probe.Signature);
            }

            _manifestPath = snapshot.Path;
            _manifestSignature = snapshot.Signature;
            _manifestAvailable = snapshot.Available;

            if (snapshot.Available)
            {
                foreach (var card in Items)
                {
                    var token = card.Item.LiveryToken;
                    card.IsApplied = token is { Length: > 0 } ? snapshot.Tokens.Contains(token) : null;
                }
            }
            else
            {
                foreach (var card in Items) card.IsApplied = null;
            }

            CanFilterApplied = snapshot.Available;
            if (!snapshot.Available) SelectedAppliedFilterIndex = 0; // 待检测时绝不筛选“未喷涂”
            AppliedSummary = snapshot.Available
                ? $"已喷涂 {Items.Count(c => c.IsApplied == true)} 个"
                : "喷涂状态：待检测";
            View.Refresh();
        }
        catch (Exception)
        {
            // 任何异常都保持三态 null（待检测），不误判为未喷涂
        }
        finally
        {
            _appliedRefreshing = false;
        }
    }

    private void EnsureManifestTimer()
    {
        if (_manifestTimer is not null) return;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        _manifestTimer = new System.Windows.Threading.DispatcherTimer(
            System.Windows.Threading.DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2.5),
        };
        _manifestTimer.Tick += async (_, _) => await RefreshAppliedStateAsync();
        _manifestTimer.Start();
    }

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

    public SaveProfile? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!Set(ref _selectedProfile, value) || value is null) return;

            Tuning.Reset();
            if (_suppressReload) return;

            _ = LoadLiveryAsync(value);
            if (!IsLiveryMode) _ = Tuning.LoadAsync(value);
        }
    }

    public IReadOnlyList<NavItem> NavItems { get; } =
    [
        new NavItem("livery", "涂装库", "LIVERIES", "\uE790"),
        new NavItem("tuning", "调校库", "TUNES", "\uE9F5"),
        new NavItem("backup", "备份", "BACKUP", "\uE81C"),
        new NavItem("telemetry", "遥测", "TELEMETRY", "\uEC4A"),
        new NavItem("settings", "设置", "SETTINGS", "\uE713"),
    ];

    private NavItem? _selectedNav;

    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            if (!Set(ref _selectedNav, value) || value is null) return;
            ApplyPage(value.Key);
        }
    }

    public string CurrentPage { get; private set; } = "livery";

    public bool IsLiveryMode => CurrentPage == "livery";
    public bool IsTuningMode => CurrentPage == "tuning";
    public bool IsBackupPage => CurrentPage == "backup";
    public bool IsTelemetryPage => CurrentPage == "telemetry";
    public bool IsSettingsPage => CurrentPage == "settings";

    public string PageTitle => _selectedNav?.Title ?? "涂装库";
    public string PageSubtitle => _selectedNav?.Subtitle ?? "LIVERIES";

    private void ApplyPage(string key)
    {
        CurrentPage = key;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentPage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLiveryMode)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTuningMode)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsBackupPage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTelemetryPage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSettingsPage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageTitle)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageSubtitle)));

        if (key == "tuning" && SelectedProfile is not null)
            _ = Tuning.LoadAsync(SelectedProfile);
    }

    public Task NavigateToAsync(string key)
    {
        var item = NavItems.First(n => n.Key == key);
        if (!ReferenceEquals(SelectedNav, item)) SelectedNav = item;
        else ApplyPage(key);

        return key == "tuning" && SelectedProfile is not null
            ? Tuning.LoadAsync(SelectedProfile)
            : Task.CompletedTask;
    }

    public Task SwitchModeAsync(bool livery) => NavigateToAsync(livery ? "livery" : "tuning");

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

    /// <summary>命令行启动参数里的缩放/排序/车型筛选覆盖。</summary>
    public void ApplyStartupOverrides(double? zoom, int? sortIndex, int? filterCarId)
    {
        if (zoom is { } zoomValue)
        {
            ZoomPercent = zoomValue;
            Tuning.ZoomPercent = zoomValue;
        }

        if (sortIndex is { } index)
        {
            if (IsLiveryMode && index < SortOptions.Count)
                SelectedSort = SortOptions[index];
            else if (index < Tuning.SortOptions.Count)
                Tuning.SelectedSort = Tuning.SortOptions[index];
        }

        if (filterCarId is { } carId)
        {
            if (IsLiveryMode)
                SelectedCarFilter = CarFilters.FirstOrDefault(f => f.CarId == carId);
            else
                Tuning.SelectedCarFilter = Tuning.CarFilters.FirstOrDefault(f => f.CarId == carId);
        }
    }

    public async Task InitializeAsync(string? rootOverride = null)
    {
        Status = "正在查找存档…";
        var profiles = await Task.Run(SaveProfiles.DiscoverAll);

        if (!string.IsNullOrWhiteSpace(rootOverride) && Directory.Exists(rootOverride))
        {
            profiles =
            [
                new SaveProfile
                {
                    Key = "manual",
                    AccountId = "manual",
                    DisplayName = "手动目录 · " + Path.GetFileName(rootOverride.TrimEnd(Path.DirectorySeparatorChar)),
                    Location = new SaveLocation
                    {
                        ContainersRoot = Path.GetFullPath(rootOverride),
                        PgsUserRoot = Directory.GetParent(rootOverride!)?.FullName ?? rootOverride!,
                        CurrentLink = Directory.GetParent(rootOverride!)?.FullName ?? rootOverride!,
                        VersionFolder = "manual",
                    },
                    ContainerCount = 0,
                    TotalBytes = 0,
                    LastModified = DateTimeOffset.Now,
                    GameRunning = false,
                },
            ];
        }

        Profiles.Clear();
        foreach (var profile in profiles) Profiles.Add(profile);

        _suppressReload = true;
        SelectedProfile = Profiles.FirstOrDefault();
        _suppressReload = false;

        if (SelectedProfile is null)
        {
            Busy = false;
            Status = "未找到 FH6 存档";
            return;
        }

        await LoadLiveryAsync(SelectedProfile);
    }

    public async Task RefreshAsync()
    {
        if (SelectedProfile is not null) await LoadLiveryAsync(SelectedProfile);
    }

    public async Task LoadLiveryAsync(SaveProfile profile)
    {
        Busy = true;
        Status = $"正在扫描 {profile.DisplayName}…";
        Items.Clear();
        Selected = null;

        var result = await Task.Run(() =>
        {
            var catalog = CarCatalog.LoadDefault(profile.Location.Game);
            return new LoadResult(catalog, LiveryLibrary.Scan(profile.Location, catalog));
        });

        CarCatalogCount = result.Catalog.Count;
        SaveRoot = profile.Location.ContainersRoot;

        foreach (var item in result.Liveries)
            Items.Add(new LiveryCard(item));

        ApplyInGameLayout();

        var mismatched = Items.Count(i => i.Mismatch);
        Status = $"{profile.DisplayName} · 涂装 {Items.Count} 个 · 车表 {CarCatalogCount} 条" +
                 (mismatched > 0 ? $" · {mismatched} 个车号不一致" : string.Empty);

        Selected = Items.FirstOrDefault();
        Busy = false;
        RebuildCarFilters();

        _manifestSignature = null;
        _manifestPath = null;
        await RefreshAppliedStateAsync(force: true);
        EnsureManifestTimer();

        _thumbnailCts?.Cancel();
        _thumbnailCts = new CancellationTokenSource();
        _ = LoadThumbnailsAsync(_thumbnailCts.Token);
    }

    private CancellationTokenSource? _thumbnailCts;

    private async Task LoadThumbnailsAsync(CancellationToken token)
    {
        var cards = Items.ToList();
        using var gate = new SemaphoreSlim(6);
        var tasks = cards.Select(async card =>
        {
            var path = card.Item.ThumbnailPath;
            if (path is null || token.IsCancellationRequested) return;

            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var image = await Task.Run(() => ThumbnailLoader.Load(path, 360), token).ConfigureAwait(false);
                if (image is null || token.IsCancellationRequested) return;

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested) card.Thumbnail = image;
                });
            }
            catch (OperationCanceledException)
            {
                // 切换存档/模式时取消
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    public async Task ReloadAfterCatalogUpdateAsync()
    {
        if (SelectedProfile is not null) await LoadLiveryAsync(SelectedProfile);

        Tuning.Reset();
        if (!IsLiveryMode && SelectedProfile is not null) await Tuning.LoadAsync(SelectedProfile);
    }

    private bool MatchesFilter(LiveryCard card) =>
        (SelectedCarFilter?.CarId is null || SelectedCarFilter.CarId == card.Item.CarId) &&
        (string.IsNullOrWhiteSpace(SearchText) || card.SearchBlob.Contains(SearchText.ToLowerInvariant())) &&
        MatchesAppliedFilter(card);

    private bool MatchesAppliedFilter(LiveryCard card) => MatchesAppliedFilter(SelectedAppliedFilterIndex, card.IsApplied);

    /// <summary>0=全部；1=仅已喷涂；2=仅未喷涂（null 待检测永不计入未喷涂）。</summary>
    public static bool MatchesAppliedFilter(int filterIndex, bool? isApplied) => filterIndex switch
    {
        1 => isApplied == true,
        2 => isApplied == false,
        _ => true,
    };

    private void RebuildCarFilters()
    {
        var previous = SelectedCarFilter?.CarId;

        CarFilters.Clear();
        CarFilters.Add(new CarFilterOption(null, "全部车型", Items.Count));

        foreach (var group in Items.GroupBy(i => i.Item.CarId)
                     .OrderBy(g => CarNameKey.StripYear(g.First().Item.CarName), StringComparer.CurrentCulture))
        {
            CarFilters.Add(new CarFilterOption(group.Key,
                group.First().Item.CarName ?? $"Car #{group.Key}", group.Count()));
        }

        _selectedCarFilter = CarFilters.FirstOrDefault(f => f.CarId == previous) ?? CarFilters[0];
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedCarFilter)));
        View.Refresh();
    }

    private sealed record LoadResult(CarCatalog Catalog, IReadOnlyList<LiveryItem> Liveries);

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}