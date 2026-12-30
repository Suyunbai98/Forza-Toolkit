using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图批量异步调度器（固定集合批加载 + 视口优先按需调度器）：
/// - 修复 FlushAsync：向 Dispatcher.InvokeAsync 透传 CancellationToken 并在收尾加超时保护，
///   彻底消除 UI 阻塞或取消时永久挂起（30 张停滞）的隐患；
/// - 并发度保守适配低核数机器（<=4 核 1 路，多核 2~3 路）；
/// - 视口优先按需调度器（ThumbnailViewportLoader）仅优先解码当前可视区及邻近缓冲卡片，
///   滚动或切换排序/筛选时将最新可见卡片置顶到队首，超大规模库自动软回收远处不可见位图，
///   使 1200+ 涂装冷启动内存峰值保持在 <=250 MB 且首屏立即可见。
/// </summary>
internal static class ThumbnailBatchLoader
{
    private const int FirstScreenCount = 30;
    private const int BatchSize = 10;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);

    public static async Task LoadAllAsync<TCard>(
        IReadOnlyList<TCard> cards,
        Func<TCard, string?> getPath,
        Action<TCard, BitmapSource> apply,
        int maxWidth,
        CancellationToken token,
        string? diagnosticsTag = null,
        Dispatcher? dispatcherOverride = null)
    {
        var candidates = new List<(TCard Card, string Path)>(cards.Count);
        foreach (var card in cards)
        {
            var path = getPath(card);
            if (!string.IsNullOrWhiteSpace(path))
                candidates.Add((card, path!));
        }

        if (candidates.Count == 0 || token.IsCancellationRequested) return;

        var dispatcher = dispatcherOverride
                         ?? System.Windows.Application.Current?.Dispatcher
                         ?? Dispatcher.FromThread(Thread.CurrentThread);
        var pending = new List<(TCard Card, BitmapSource Image)>(BatchSize);
        var pendingGate = new object();
        var lastFlushTs = Stopwatch.GetTimestamp();
        var cacheHits = 0;
        var coldDecodes = 0;

        async Task FlushAsync(bool force, CancellationToken flushToken)
        {
            List<(TCard Card, BitmapSource Image)>? batch = null;
            lock (pendingGate)
            {
                if (pending.Count == 0) return;
                if (!force &&
                    pending.Count < BatchSize &&
                    Stopwatch.GetElapsedTime(lastFlushTs) < FlushInterval)
                    return;

                batch = new List<(TCard Card, BitmapSource Image)>(pending);
                pending.Clear();
                lastFlushTs = Stopwatch.GetTimestamp();
            }

            if (batch is null || flushToken.IsCancellationRequested) return;

            var targetDispatcher = dispatcherOverride ?? System.Windows.Application.Current?.Dispatcher ?? dispatcher;
            if (targetDispatcher is null || targetDispatcher.HasShutdownStarted || targetDispatcher.HasShutdownFinished) return;

            try
            {
                await targetDispatcher.InvokeAsync(() =>
                {
                    if (flushToken.IsCancellationRequested) return;
                    foreach (var (card, image) in batch)
                        apply(card, image);
                }, DispatcherPriority.Background, flushToken);
            }
            catch (OperationCanceledException) { /* 取消或超时忽略 */ }
            catch (Exception) { /* 窗口关闭瞬间的调度异常忽略 */ }
        }

        var degree = ThumbnailLoader.DecodeConcurrency;

        async Task RunSliceAsync(IEnumerable<(TCard Card, string Path)> slice)
        {
            using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var periodicFlusher = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(FlushInterval);
                    while (await timer.WaitForNextTickAsync(flushCts.Token).ConfigureAwait(false))
                        await FlushAsync(force: false, flushCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { /* 正常结束 */ }
            }, CancellationToken.None);

            try
            {
                await Parallel.ForEachAsync(
                    slice,
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = degree,
                        CancellationToken = token,
                    },
                    async (item, ct) =>
                    {
                        if (ct.IsCancellationRequested) return;

                        var image = ThumbnailLoader.Load(item.Path, out var hit, maxWidth, cancellationToken: ct);
                        if (image is null || ct.IsCancellationRequested) return;

                        if (hit) Interlocked.Increment(ref cacheHits);
                        else Interlocked.Increment(ref coldDecodes);

                        var shouldFlush = false;
                        lock (pendingGate)
                        {
                            pending.Add((item.Card, image));
                            if (pending.Count >= BatchSize || Stopwatch.GetElapsedTime(lastFlushTs) >= FlushInterval)
                                shouldFlush = true;
                        }

                        if (shouldFlush)
                            await FlushAsync(force: false, ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 切换存档/模式/取消时立即退出
            }
            finally
            {
                try { flushCts.Cancel(); } catch { /* 忽略 */ }
                try { await periodicFlusher.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { /* 忽略 */ }
                if (!token.IsCancellationRequested)
                {
                    using var finalTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    finalTimeout.CancelAfter(500);
                    await FlushAsync(force: true, finalTimeout.Token).ConfigureAwait(false);
                }
            }
        }

        if (candidates.Count <= FirstScreenCount)
        {
            await RunSliceAsync(candidates).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(diagnosticsTag) && !token.IsCancellationRequested)
                StartupDiagnostics.Mark(diagnosticsTag + ".AllDone", $"count={candidates.Count} hit={cacheHits} cold={coldDecodes}");
            return;
        }

        await RunSliceAsync(candidates.Take(FirstScreenCount)).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(diagnosticsTag) && !token.IsCancellationRequested)
            StartupDiagnostics.Mark(diagnosticsTag + ".First30Done", $"hit={cacheHits} cold={coldDecodes}");

        if (!token.IsCancellationRequested)
        {
            await RunSliceAsync(candidates.Skip(FirstScreenCount)).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(diagnosticsTag) && !token.IsCancellationRequested)
                StartupDiagnostics.Mark(diagnosticsTag + ".AllDone", $"count={candidates.Count} hit={cacheHits} cold={coldDecodes}");
        }
    }
}

/// <summary>
/// 视口优先按需缩略图加载器：
/// - 仅按当前可见索引区间（及邻近缓冲）解码缩略图，滚动/切换排序时把最新可视区卡片插入队首；
/// - 批次回填到 DispatcherPriority.Background 并透传 CancellationToken，防止阻塞或取消挂起；
/// - 当大库已加载位图超过 MaxRetainedBitmaps（默认 240）时自动软回收远离视口且非当前选中的卡片位图，
///   避免 1200+ 涂装把内存推高到 600+ MB；滚回时毫秒级命中磁盘缓存。
/// </summary>
internal sealed class ThumbnailViewportLoader<TCard> : IDisposable where TCard : class
{
    private const int BatchSize = 8;
    private const int MaxRetainedBitmaps = 240;
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);

    private readonly Func<TCard, string?> _getPath;
    private readonly Func<TCard, BitmapSource?> _getImage;
    private readonly Action<TCard, BitmapSource?> _setImage;
    private readonly Func<TCard?> _getPinned;
    private readonly int _maxWidth;
    private readonly string _diagnosticsTag;
    private readonly Dispatcher? _dispatcher;
    private readonly Func<string, CancellationToken, (BitmapSource? Image, bool CacheHit)>? _decodeOverride;
    private readonly int? _workerDegreeOverride;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _token;

    private readonly object _queueGate = new();
    private readonly LinkedList<TCard> _queue = new();
    private readonly Dictionary<TCard, LinkedListNode<TCard>> _queuedNodes = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TCard> _queuedOrInFlight = new(ReferenceEqualityComparer.Instance);
    private readonly SemaphoreSlim _workSignal = new(0);

    private readonly object _pendingGate = new();
    private readonly List<(TCard Card, BitmapSource Image)> _pending = new(BatchSize);
    private readonly SemaphoreSlim _flushSignal = new(0, 1);
    private long _lastFlushTs = Stopwatch.GetTimestamp();

    // 仅在 UI 线程维护已加载卡片顺序（用于超大库远离视口时的软回收）
    private readonly LinkedList<TCard> _loadedOrder = new();
    private readonly Dictionary<TCard, LinkedListNode<TCard>> _loadedNodes = new(ReferenceEqualityComparer.Instance);
    private HashSet<TCard> _lastProtectedSet = new(ReferenceEqualityComparer.Instance);

    private int _workersStarted;
    private int _initialBatchLogged;
    private int _initialBatchTarget;
    private int _completedCount;
    private int _cacheHits;
    private int _coldDecodes;
    private volatile bool _disposed;

    public ThumbnailViewportLoader(
        Func<TCard, string?> getPath,
        Func<TCard, BitmapSource?> getImage,
        Action<TCard, BitmapSource?> setImage,
        Func<TCard?> getPinned,
        int maxWidth,
        string diagnosticsTag,
        Dispatcher? dispatcher = null,
        Func<string, CancellationToken, (BitmapSource? Image, bool CacheHit)>? decodeOverride = null,
        int? workerDegreeOverride = null)
    {
        _getPath = getPath;
        _getImage = getImage;
        _setImage = setImage;
        _getPinned = getPinned;
        _maxWidth = maxWidth;
        _diagnosticsTag = diagnosticsTag;
        _dispatcher = dispatcher ?? System.Windows.Application.Current?.Dispatcher ?? Dispatcher.FromThread(Thread.CurrentThread);
        _decodeOverride = decodeOverride;
        _workerDegreeOverride = workerDegreeOverride;
        _token = _cts.Token;
    }

    /// <summary>在 UI 线程调用：将当前可视及缓冲卡片推至解码队列最前，并在超大库下软回收远离视口的位图。</summary>
    public void Prioritize(IReadOnlyList<TCard> targets, IReadOnlyList<TCard>? retainWindow = null)
    {
        if (_disposed || targets.Count == 0) return;

        // 仅在传入完整视口保护窗口（retainWindow != null）时重建 _lastProtectedSet；
        // 单点优先请求（如 Selected 变更传 retainWindow: null）保留原视口保护集并仅追加目标项，且不触发误回收。
        if (retainWindow is not null)
        {
            var protectedSet = new HashSet<TCard>(ReferenceEqualityComparer.Instance);
            foreach (var card in targets) protectedSet.Add(card);
            foreach (var card in retainWindow) protectedSet.Add(card);
            if (_getPinned() is { } pinned) protectedSet.Add(pinned);
            _lastProtectedSet = protectedSet;
        }
        else
        {
            foreach (var card in targets) _lastProtectedSet.Add(card);
            if (_getPinned() is { } pinned) _lastProtectedSet.Add(pinned);
        }

        var added = 0;
        lock (_queueGate)
        {
            if (_disposed) return;

            // 逆序 AddFirst，使 targets[0] 位于队首、优先解码。
            for (var i = targets.Count - 1; i >= 0; i--)
            {
                var card = targets[i];
                if (_getImage(card) is not null) continue;
                if (string.IsNullOrWhiteSpace(_getPath(card))) continue;

                // 若卡片已在队列中等待解码，直接移动到队首插队（不额外 Release _workSignal）。
                if (_queuedNodes.TryGetValue(card, out var queuedNode))
                {
                    if (!ReferenceEquals(_queue.First, queuedNode))
                    {
                        _queue.Remove(queuedNode);
                        _queue.AddFirst(queuedNode);
                    }
                    continue;
                }

                // 若已在后台解码中，则保持跳过；否则新入队到队首。
                if (!_queuedOrInFlight.Add(card)) continue;

                var node = _queue.AddFirst(card);
                _queuedNodes[card] = node;
                added++;
            }

            if (_initialBatchTarget == 0 && added > 0)
                _initialBatchTarget = added;
        }

        if (added > 0)
        {
            EnsureWorkersStarted();
            try { _workSignal.Release(added); }
            catch (ObjectDisposedException) { /* 忽略 */ }
        }

        if (retainWindow is not null)
            EvictDistantOnUiThread();
    }

    private void EnsureWorkersStarted()
    {
        lock (_queueGate)
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _workersStarted, 1) != 0) return;
        }

        var token = _token;
        var degree = _workerDegreeOverride is { } d ? Math.Max(1, d) : ThumbnailLoader.DecodeConcurrency;
        for (var i = 0; i < degree; i++)
            _ = Task.Run(() => WorkerLoopAsync(token), CancellationToken.None);

        _ = Task.Run(() => PeriodicFlushLoopAsync(token), CancellationToken.None);
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _workSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            TCard? card = null;
            lock (_queueGate)
            {
                if (_queue.First is { } first)
                {
                    card = first.Value;
                    _queue.RemoveFirst();
                    _queuedNodes.Remove(card);
                }
            }

            if (card is null) continue;

            try
            {
                var path = _getPath(card);
                if (string.IsNullOrWhiteSpace(path) || ct.IsCancellationRequested) continue;

                BitmapSource? image;
                bool hit;
                if (_decodeOverride is not null)
                {
                    (image, hit) = _decodeOverride(path!, ct);
                }
                else
                {
                    image = ThumbnailLoader.Load(path, out hit, _maxWidth, cancellationToken: ct);
                }
                if (image is not null && !ct.IsCancellationRequested)
                {
                    if (hit) Interlocked.Increment(ref _cacheHits);
                    else Interlocked.Increment(ref _coldDecodes);

                    var shouldFlush = false;
                    var signalFlushLoop = false;
                    lock (_pendingGate)
                    {
                        _pending.Add((card, image));
                        if (_pending.Count >= BatchSize || Stopwatch.GetElapsedTime(_lastFlushTs) >= FlushInterval)
                            shouldFlush = true;
                        else if (_pending.Count == 1)
                            signalFlushLoop = true;
                    }

                    if (shouldFlush)
                        await FlushAsync(force: false, ct).ConfigureAwait(false);
                    else if (signalFlushLoop)
                        ReleaseFlushSignal();
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // 单张解码异常不影响其他卡片
            }
            finally
            {
                lock (_queueGate)
                {
                    _queuedOrInFlight.Remove(card);
                }

                var done = Interlocked.Increment(ref _completedCount);
                var target = Volatile.Read(ref _initialBatchTarget);
                if (target > 0 && done >= target && Interlocked.Exchange(ref _initialBatchLogged, 1) == 0)
                {
                    await FlushAsync(force: true, ct).ConfigureAwait(false);
                    if (!ct.IsCancellationRequested && !string.IsNullOrEmpty(_diagnosticsTag))
                    {
                        StartupDiagnostics.Mark(
                            _diagnosticsTag + ".ViewportReady",
                            $"loaded={done} hit={Volatile.Read(ref _cacheHits)} cold={Volatile.Read(ref _coldDecodes)}");
                    }
                }
            }
        }
    }

    private void ReleaseFlushSignal()
    {
        if (_disposed) return;
        try { _flushSignal.Release(); }
        catch (SemaphoreFullException) { /* 已有待处理刷新信号 */ }
        catch (ObjectDisposedException) { /* 停机竞态忽略 */ }
    }

    private async Task PeriodicFlushLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await _flushSignal.WaitAsync(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;

                await Task.Delay(FlushInterval, ct).ConfigureAwait(false);
                await FlushAsync(force: false, ct).ConfigureAwait(false);

                bool hasMore;
                lock (_pendingGate)
                {
                    hasMore = _pending.Count > 0;
                }
                if (hasMore)
                    ReleaseFlushSignal();
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (ObjectDisposedException)
        {
            // 停机竞态忽略
        }
    }

    private async Task FlushAsync(bool force, CancellationToken ct)
    {
        List<(TCard Card, BitmapSource Image)>? batch = null;
        lock (_pendingGate)
        {
            if (_pending.Count == 0) return;
            if (!force &&
                _pending.Count < BatchSize &&
                Stopwatch.GetElapsedTime(_lastFlushTs) < FlushInterval)
                return;

            batch = new List<(TCard Card, BitmapSource Image)>(_pending);
            _pending.Clear();
            _lastFlushTs = Stopwatch.GetTimestamp();
        }

        if (batch is null || ct.IsCancellationRequested) return;

        var targetDispatcher = System.Windows.Application.Current?.Dispatcher ?? _dispatcher;
        if (targetDispatcher is null || targetDispatcher.HasShutdownStarted || targetDispatcher.HasShutdownFinished) return;

        try
        {
            await targetDispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || _disposed) return;
                foreach (var (card, image) in batch)
                {
                    _setImage(card, image);
                    TrackLoadedOnUiThread(card);
                }
                EvictDistantOnUiThread();
            }, DispatcherPriority.Background, ct);
        }
        catch (OperationCanceledException) { /* 取消忽略 */ }
        catch (Exception) { /* 窗口关闭瞬间调度异常忽略 */ }
    }

    private void TrackLoadedOnUiThread(TCard card)
    {
        if (_loadedNodes.TryGetValue(card, out var existing))
        {
            _loadedOrder.Remove(existing);
            _loadedOrder.AddLast(existing);
            return;
        }

        var node = _loadedOrder.AddLast(card);
        _loadedNodes[card] = node;
    }

    private void EvictDistantOnUiThread()
    {
        if (_loadedOrder.Count <= MaxRetainedBitmaps) return;

        var pinned = _getPinned();
        var protectedSet = _lastProtectedSet;
        var node = _loadedOrder.First;
        while (node is not null && _loadedOrder.Count > MaxRetainedBitmaps)
        {
            var next = node.Next;
            var candidate = node.Value;
            if (!ReferenceEquals(candidate, pinned) && !protectedSet.Contains(candidate))
            {
                _loadedOrder.Remove(node);
                _loadedNodes.Remove(candidate);
                _setImage(candidate, null);
            }
            node = next;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { /* 忽略 */ }
        lock (_queueGate)
        {
            _queue.Clear();
            _queuedNodes.Clear();
            _queuedOrInFlight.Clear();
        }
        try { _workSignal.Dispose(); } catch { /* 忽略 */ }
        try { _flushSignal.Dispose(); } catch { /* 忽略 */ }
        try { _cts.Dispose(); } catch { /* 忽略 */ }
    }
}
