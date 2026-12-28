using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图批量异步调度器：
/// 1) 优先加载首屏前 30 张卡片，再加载剩余卡片；
/// 2) 仅保留轻度调度并发（冷解码由 ThumbnailLoader 全局信号量严格限流至 2~3 路）；
/// 3) 每攒够 10 张或超过 50ms 合并一次 DispatcherPriority.Background 回填，避免抢占 UI 线程与高频重排。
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
        CancellationToken token)
    {
        var candidates = new List<(TCard Card, string Path)>(cards.Count);
        foreach (var card in cards)
        {
            var path = getPath(card);
            if (!string.IsNullOrWhiteSpace(path))
                candidates.Add((card, path!));
        }

        if (candidates.Count == 0 || token.IsCancellationRequested) return;

        var dispatcher = System.Windows.Application.Current?.Dispatcher
                         ?? Dispatcher.FromThread(Thread.CurrentThread);
        var pending = new List<(TCard Card, BitmapSource Image)>(BatchSize);
        var pendingGate = new object();
        var lastFlushTs = Stopwatch.GetTimestamp();

        async Task FlushAsync(bool force)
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

            if (batch is null || token.IsCancellationRequested) return;

            var targetDispatcher = System.Windows.Application.Current?.Dispatcher ?? dispatcher;
            if (targetDispatcher is null || targetDispatcher.HasShutdownStarted || targetDispatcher.HasShutdownFinished) return;

            try
            {
                await targetDispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested) return;
                    foreach (var (card, image) in batch)
                        apply(card, image);
                }, DispatcherPriority.Background);
            }
            catch (OperationCanceledException) { /* 取消忽略 */ }
            catch (Exception) { /* 窗口关闭瞬间的调度异常忽略 */ }
        }

        var degree = Math.Clamp(Environment.ProcessorCount / 2, 2, 4);

        async Task RunSliceAsync(IEnumerable<(TCard Card, string Path)> slice)
        {
            using var flushCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            var periodicFlusher = Task.Run(async () =>
            {
                try
                {
                    using var timer = new PeriodicTimer(FlushInterval);
                    while (await timer.WaitForNextTickAsync(flushCts.Token).ConfigureAwait(false))
                        await FlushAsync(force: false).ConfigureAwait(false);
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

                        var image = ThumbnailLoader.Load(item.Path, maxWidth, cancellationToken: ct);
                        if (image is null || ct.IsCancellationRequested) return;

                        var shouldFlush = false;
                        lock (pendingGate)
                        {
                            pending.Add((item.Card, image));
                            if (pending.Count >= BatchSize || Stopwatch.GetElapsedTime(lastFlushTs) >= FlushInterval)
                                shouldFlush = true;
                        }

                        if (shouldFlush)
                            await FlushAsync(force: false).ConfigureAwait(false);
                    }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 切换存档/模式时取消
            }
            finally
            {
                try { flushCts.Cancel(); } catch { /* 忽略 */ }
                try { await periodicFlusher.ConfigureAwait(false); } catch { /* 忽略 */ }
                await FlushAsync(force: true).ConfigureAwait(false);
            }
        }

        if (candidates.Count <= FirstScreenCount)
        {
            await RunSliceAsync(candidates).ConfigureAwait(false);
            return;
        }

        // 先优先解码首屏可视区前 30 张，再调度剩余卡片。
        await RunSliceAsync(candidates.Take(FirstScreenCount)).ConfigureAwait(false);
        if (!token.IsCancellationRequested)
            await RunSliceAsync(candidates.Skip(FirstScreenCount)).ConfigureAwait(false);
    }
}
