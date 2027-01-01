using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using FH6Manager.App.Services;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;

namespace FH6Manager.App.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private string _searchText = string.Empty;
    private LiveryCard? _selected;
    private SaveProfile? _selectedProfile;
    private string _status = "正在扫描存档…";
    private bool _busy;
    private bool _suppressReload;
    private int _loadGeneration;
    private bool _disposed;
    private bool _isSidebarCollapsed;
    private bool _compactLiveryBadges = SettingsStore.Current.CompactLiveryBadges;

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

        Update = new UpdateCoordinator();
        Update.PropertyChanged += OnUpdatePropertyChanged;

        _items = new BulkObservableCollection<LiveryCard>();
        Items = _items;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is LiveryCard card && MatchesFilter(card);
        ApplySort();
    }

    private readonly BulkObservableCollection<LiveryCard> _items;

    public TuningViewModel Tuning { get; } = new();
    public UpdateCoordinator Update { get; }

    private void OnUpdatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(UpdateCoordinator.HasAvailableUpdate) or nameof(UpdateCoordinator.AvailableVersionText)))
            return;

        var settingsNav = NavItems.FirstOrDefault(n => n.Key == "settings");
        if (settingsNav is null) return;
        settingsNav.HasBadge = Update.HasAvailableUpdate;
        settingsNav.BadgeToolTip = Update.HasAvailableUpdate
            ? $"发现新版本 {Update.AvailableVersionText}"
            : null;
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

    // ---- 侧栏折叠（仅运行时生效，不持久化）与简洁角标 ----
    public bool IsSidebarCollapsed
    {
        get => _isSidebarCollapsed;
        set => Set(ref _isSidebarCollapsed, value);
    }

    public bool CompactLiveryBadges
    {
        get => _compactLiveryBadges;
        set
        {
            if (!Set(ref _compactLiveryBadges, value)) return;
            foreach (var card in Items)
                card.CompactBadges = value;
        }
    }

    // ---- 已喷涂检测（.manifest 三态）----
    public IReadOnlyList<string> AppliedFilterOptions { get; } = ["喷涂: 全部", "仅已喷涂", "仅未喷涂"];

    private int _selectedAppliedFilterIndex;
    public int SelectedAppliedFilterIndex
    {
        get => _selectedAppliedFilterIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, 2);
            if (!CanFilterApplied && clamped != 0) clamped = 0;
            if (Set(ref _selectedAppliedFilterIndex, clamped))
            {
                View.Refresh();
                RequestInitialViewportThumbnails();
            }
        }
    }

    private bool _canFilterApplied;
    public bool CanFilterApplied
    {
        get => _canFilterApplied;
        private set
        {
            if (Set(ref _canFilterApplied, value))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AppliedFilterTooltip)));
        }
    }

    public string AppliedFilterTooltip => CanFilterApplied
        ? "按游戏内是否已喷涂筛选"
        : "待检测：未找到或无法读取游戏缩略图清单 .manifest，已禁用喷涂筛选。";

    private string _appliedSummary = "喷涂状态：待检测";
    public string AppliedSummary
    {
        get => _appliedSummary;
        private set => Set(ref _appliedSummary, value);
    }

    private System.Windows.Threading.DispatcherTimer? _manifestTimer;
    private bool _appliedRefreshing;
    private bool _pendingForceRefresh;
    private string? _manifestPath;
    private string? _manifestAccountId;
    private (long Length, long Ticks)? _manifestSignature;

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
        if (_appliedRefreshing)
        {
            if (force) _pendingForceRefresh = true;
            return;
        }

        _appliedRefreshing = true;

        try
        {
            do
            {
                var currentForce = force || _pendingForceRefresh;
                force = false;
                _pendingForceRefresh = false;
                var accountId = SelectedProfile?.AccountId;

                try
                {
                    // 先只读 (Length, LastWriteTimeUtc) 轻量签名；未变化且账号未切换时不重读/重解析整个 manifest。
                    var probe = await Task.Run(ProbeManifest);
                    if (!currentForce && !_pendingForceRefresh &&
                        probe.Path == _manifestPath &&
                        probe.Signature == _manifestSignature &&
                        string.Equals(accountId, _manifestAccountId, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (_pendingForceRefresh)
                        continue;

                    AppliedSnapshot snapshot;
                    if (probe.Path is null)
                    {
                        snapshot = new AppliedSnapshot(false, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, probe.Signature);
                    }
                    else
                    {
                        var result = await Task.Run(() => ThumbnailCacheManifest.LoadApplied(probe.Path, accountId));
                        snapshot = new AppliedSnapshot(
                            result.Available,
                            new HashSet<string>(result.AppliedTokens, StringComparer.OrdinalIgnoreCase),
                            probe.Path,
                            probe.Signature);
                    }

                    _manifestPath = snapshot.Path;
                    _manifestAccountId = accountId;
                    _manifestSignature = snapshot.Signature;

                    var appliedCount = 0;
                    if (snapshot.Available)
                    {
                        foreach (var card in Items)
                        {
                            var tokens = card.Item.LiveryTokens;
                            var applied = tokens.Count > 0
                                ? tokens.Any(snapshot.Tokens.Contains)
                                : (bool?)null;
                            card.IsApplied = applied;
                            if (applied == true) appliedCount++;
                        }
                    }
                    else
                    {
                        foreach (var card in Items) card.IsApplied = null;
                    }

                    CanFilterApplied = snapshot.Available;
                    var filterIndexBefore = SelectedAppliedFilterIndex;
                    if (!snapshot.Available) SelectedAppliedFilterIndex = 0; // 待检测时绝不筛选“未喷涂”
                    AppliedSummary = snapshot.Available
                        ? $"已喷涂 {appliedCount} 个"
                        : "喷涂状态：待检测";
                    if (Status.StartsWith("涂装 ", StringComparison.Ordinal))
                        Status = BuildSummaryStatus();

                    // 仅在启用已喷涂/未喷涂筛选且未被上述归零触发刷新时才重建 View，避免常规态 2.5s 轮询反复整表重排。
                    if (SelectedAppliedFilterIndex != 0)
                    {
                        View.Refresh();
                        RequestInitialViewportThumbnails();
                    }
                    else if (currentForce)
                    {
                        StartupDiagnostics.Mark("RefreshAppliedStateAsync", $"available={snapshot.Available} applied={appliedCount}");
                    }
                    _ = filterIndexBefore;
                }
                catch (Exception)
                {
                    // 任何异常都保持三态 null（待检测），不误判为未喷涂
                }
            }
            while (_pendingForceRefresh);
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
            if (Set(ref _searchText, value ?? string.Empty))
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSearchText)));
                View.Refresh();
                RequestInitialViewportThumbnails();
            }
        }
    }

    public bool HasSearchText => !string.IsNullOrEmpty(_searchText);

    public LiveryCard? Selected
    {
        get => _selected;
        set
        {
            if (Set(ref _selected, value) && value is { Thumbnail: null })
                _viewportLoader?.Prioritize([value]);
        }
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

        if (sortIndex is { } index && index >= 0)
        {
            if (IsLiveryMode && index < SortOptions.Count)
                SelectedSort = SortOptions[index];
            else if (index < Tuning.SortOptions.Count)
                Tuning.SelectedSort = Tuning.SortOptions[index];
        }

        if (filterCarId is { } carId)
        {
            if (IsLiveryMode)
            {
                var brand = Items.FirstOrDefault(i => i.Item.CarId == carId)?.Brand;
                SelectedCarFilter = brand is null
                    ? null
                    : CarFilters.FirstOrDefault(f => string.Equals(f.Brand, brand, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                var brand = Tuning.Items.FirstOrDefault(i => i.Item.CarId == carId)?.Brand;
                Tuning.SelectedCarFilter = brand is null
                    ? null
                    : Tuning.CarFilters.FirstOrDefault(f => string.Equals(f.Brand, brand, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    public async Task InitializeAsync(string? rootOverride = null)
    {
        Status = "正在查找存档…";
        var discoverSw = Stopwatch.StartNew();
        var profiles = await Task.Run(SaveProfiles.DiscoverAll);
        StartupDiagnostics.Mark(
            "SaveProfiles.DiscoverAll",
            $"profiles={profiles.Count} containers={profiles.Sum(p => p.ContainerCount)} ms={discoverSw.ElapsedMilliseconds}");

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
        if (SelectedProfile is null) return;
        if (IsTuningMode)
        {
            Tuning.Reset();
            await Tuning.LoadAsync(SelectedProfile);
            return;
        }

        await LoadLiveryAsync(SelectedProfile);
    }

    private const int InitialPrefetchCount = 36;
    private const int SmallLibraryEagerThreshold = 60;

    public async Task LoadLiveryAsync(SaveProfile profile)
    {
        var gen = Interlocked.Increment(ref _loadGeneration);
        _viewportLoader?.Dispose();
        _viewportLoader = null;

        Busy = true;
        Status = $"正在扫描 {profile.DisplayName}…";

        var timing = SettingsStore.Current.InGame.Snapshot();
        var compactBadges = _compactLiveryBadges;
        var scanSw = Stopwatch.StartNew();

        var result = await Task.Run(() =>
        {
            var catalog = CarCatalog.LoadDefault(profile.Location.Game);
            var liveries = LiveryLibrary.Scan(profile.Location, catalog);
            var layout = InGameLiveryLayout.Build(liveries, timing.Rows, timing.ServerLiveriesOffset);
            var cards = new List<LiveryCard>(liveries.Count);
            var withThumb = 0;

            foreach (var item in liveries)
            {
                var card = new LiveryCard(item) { CompactBadges = compactBadges };
                if (layout.TryGetSlot(item.ContainerName, out var slot))
                    card.SetGameSlot(slot);
                if (!string.IsNullOrWhiteSpace(item.ThumbnailPath))
                    withThumb++;
                cards.Add(card);
            }

            var filters = BuildCarFilters(cards);
            return new LoadResult(catalog, layout, cards, filters, withThumb);
        });

        StartupDiagnostics.Mark(
            "LiveryLibrary.Scan",
            $"count={result.Cards.Count} withThumb={result.WithThumbnailCount} ms={scanSw.ElapsedMilliseconds}");

        if (gen != _loadGeneration || _disposed) return;

        var uiBindSw = Stopwatch.StartNew();
        Selected = null;
        CarCatalogCount = result.Catalog.Count;
        SaveRoot = profile.Location.ContainersRoot;
        GameLayout = result.Layout;
        ApplyCarFilters(result.Filters, refreshView: false);
        _items.ReplaceAll(result.Cards);

        CanFilterApplied = false;
        Status = BuildSummaryStatus();
        Selected = View.Cast<LiveryCard>().FirstOrDefault() ?? Items.FirstOrDefault();
        Busy = false;

        StartupDiagnostics.Mark("LoadLiveryAsync.UiBind", $"items={Items.Count} ms={uiBindSw.ElapsedMilliseconds}");

        _manifestSignature = null;
        _manifestPath = null;
        await RefreshAppliedStateAsync(force: true);
        if (gen != _loadGeneration || _disposed) return;

        EnsureManifestTimer();

        _viewportLoader = new ThumbnailViewportLoader<LiveryCard>(
            card => card.Item.ThumbnailPath,
            card => card.Thumbnail as BitmapSource,
            (card, image) => card.Thumbnail = image,
            () => Selected,
            maxWidth: 360,
            diagnosticsTag: "ThumbnailBatchLoader.Livery");

        RequestInitialViewportThumbnails();
    }

    private ThumbnailViewportLoader<LiveryCard>? _viewportLoader;

    private void RequestInitialViewportThumbnails()
    {
        if (_viewportLoader is null) return;
        var count = Items.Count;
        if (count == 0) return;

        var last = count <= SmallLibraryEagerThreshold ? count - 1 : Math.Min(count - 1, InitialPrefetchCount - 1);
        RequestVisibleThumbnails(0, last);
    }

    /// <summary>由虚拟化面板通知当前可见索引区间（按 View 实际排序顺序优先解码视口卡片）。</summary>
    public void RequestVisibleThumbnails(int firstIndex, int lastIndex)
    {
        var loader = _viewportLoader;
        if (loader is null || _disposed) return;

        var lcv = View as ListCollectionView;
        IReadOnlyList<LiveryCard>? fallback = lcv is null ? View.Cast<LiveryCard>().ToList() : null;
        var count = lcv?.Count ?? fallback!.Count;
        if (count == 0) return;

        LiveryCard? GetAt(int index) =>
            lcv is not null ? lcv.GetItemAt(index) as LiveryCard : fallback![index];

        var start = Math.Clamp(firstIndex, 0, count - 1);
        var end = Math.Clamp(lastIndex, start, count - 1);

        // 小库全量预加载；大库仅优先解码可见区 + 适量邻近缓冲，严格控内存与 CPU。
        int fetchStart;
        int fetchEnd;
        if (count <= SmallLibraryEagerThreshold)
        {
            fetchStart = 0;
            fetchEnd = count - 1;
        }
        else
        {
            fetchStart = Math.Max(0, start - 6);
            fetchEnd = Math.Min(count - 1, end + 12);
        }

        var targets = new List<LiveryCard>(fetchEnd - fetchStart + 2);
        // 当前选中项（详情栏展示）与可见区卡片排最前，缓冲行排后面，确保首屏与详情图最先出现
        if (Selected is { Thumbnail: null } selectedCard) targets.Add(selectedCard);
        for (var i = start; i <= end; i++)
            if (GetAt(i) is { } card) targets.Add(card);
        for (var i = end + 1; i <= fetchEnd; i++)
            if (GetAt(i) is { } card) targets.Add(card);
        for (var i = start - 1; i >= fetchStart; i--)
            if (GetAt(i) is { } card) targets.Add(card);

        var retainStart = Math.Max(0, start - 36);
        var retainEnd = Math.Min(count - 1, end + 36);
        var retainWindow = new List<LiveryCard>(retainEnd - retainStart + 1);
        for (var i = retainStart; i <= retainEnd; i++)
            if (GetAt(i) is { } card) retainWindow.Add(card);

        loader.Prioritize(targets, retainWindow);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _manifestTimer?.Stop();
        _manifestTimer = null;

        _viewportLoader?.Dispose();
        _viewportLoader = null;

        Tuning.Dispose();
        Update.PropertyChanged -= OnUpdatePropertyChanged;
        Update.Dispose();
    }

    public async Task ReloadAfterCatalogUpdateAsync()
    {
        Livery3DService.Instance.InvalidateCarCatalog();
        if (SelectedProfile is not null) await LoadLiveryAsync(SelectedProfile);

        Tuning.Reset();
        if (!IsLiveryMode && SelectedProfile is not null) await Tuning.LoadAsync(SelectedProfile);
    }

    private string BuildSummaryStatus()
    {
        var appliedPart = CanFilterApplied
            ? $" · 已喷涂 {Items.Count(c => c.IsApplied == true)} 个"
            : string.Empty;
        var mismatched = Items.Count(i => i.Mismatch);
        var mismatchPart = mismatched > 0 ? $" · {mismatched} 个车号不一致" : string.Empty;
        return $"涂装 {Items.Count} 个{appliedPart} · 车表 {CarCatalogCount} 条{mismatchPart}";
    }

    private bool MatchesFilter(LiveryCard card) =>
        (SelectedCarFilter?.Brand is null ||
         string.Equals(SelectedCarFilter.Brand, card.Brand, StringComparison.OrdinalIgnoreCase)) &&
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

    internal void RebuildCarFilters() => ApplyCarFilters(BuildCarFilters(Items), refreshView: true);

    private static List<CarFilterOption> BuildCarFilters(IReadOnlyList<LiveryCard> cards)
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

    private sealed record LoadResult(
        CarCatalog Catalog,
        InGameLiveryLayout Layout,
        List<LiveryCard> Cards,
        List<CarFilterOption> Filters,
        int WithThumbnailCount);

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}