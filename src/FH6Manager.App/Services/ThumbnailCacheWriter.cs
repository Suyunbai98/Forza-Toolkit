using System.Threading.Channels;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图磁盘缓存异步单线程写盘器：
/// - 有界队列（容量 64，DropOldest），队列满直接丢弃旧写请求，绝不阻塞 UI / 解码线程，不堆积内存；
/// - 专用低优先级（BelowNormal）单消费者线程顺序写盘，消除多线程 .tmp→Move 争抢与杀软过滤驱动扫描风暴；
/// - 退出时限时 500ms 取消并安全收尾，不卡住程序关闭。
/// </summary>
public static class ThumbnailCacheWriter
{
    public const int QueueCapacity = 64;

    private readonly record struct CacheWriteItem(string Key, int Width, int Height, int Stride, byte[] Pixels, long Generation);

    private static readonly object LifecycleGate = new();
    private static readonly List<TaskCompletionSource> PendingClears = new();
    private static Channel<CacheWriteItem>? _channel;
    private static CancellationTokenSource? _cts;
    private static Thread? _worker;
    private static volatile bool _stopped;
    private static int _pendingCount;
    private static long _clearGeneration;
    private static readonly ManualResetEventSlim IdleEvent = new(initialState: true);

    /// <summary>当前队列中尚未落盘的写请求数量（供测试与诊断观测）。</summary>
    public static int PendingCount => Math.Max(0, Volatile.Read(ref _pendingCount));

    /// <summary>提交已拷贝的托管 BGRA 像素到异步落盘队列；不可写或已停止时静默返回 false。</summary>
    public static bool TryEnqueue(string key, int width, int height, int stride, byte[] pixels)
    {
        if (_stopped || string.IsNullOrWhiteSpace(key) || width <= 0 || height <= 0 || stride < width * 4 || pixels.Length < stride * height)
            return false;
        if (!ThumbnailCache.Enabled)
            return false;

        var channel = EnsureStarted();
        if (channel is null) return false;

        var generation = Volatile.Read(ref _clearGeneration);
        Interlocked.Increment(ref _pendingCount);
        IdleEvent.Reset();

        // DropOldest 模式下 TryWrite 恒为 true；若通道刚被 Stop 关闭则返回 false 并修正计数。
        if (!channel.Writer.TryWrite(new CacheWriteItem(key, width, height, stride, pixels, generation)))
        {
            DecrementPending();
            return false;
        }

        return true;
    }

    /// <summary>
    /// 递增代际号使队列中全部未落盘旧任务即时失效，并与写盘线程串行执行目录清空，杜绝清理与后台写盘竞态。
    /// </summary>
    public static Task ClearAsync()
    {
        Interlocked.Increment(ref _clearGeneration);

        Channel<CacheWriteItem>? channel;
        TaskCompletionSource? tcs = null;

        lock (LifecycleGate)
        {
            if (_stopped || _channel is null || _worker is null || !_worker.IsAlive)
            {
                ThumbnailCache.Clear();
                return Task.CompletedTask;
            }

            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            PendingClears.Add(tcs);
            channel = _channel;
        }

        Interlocked.Increment(ref _pendingCount);
        IdleEvent.Reset();

        // 推入 Generation=-1 哨兵项唤醒写盘线程（即使被 DropOldest 挤掉，仍有其他新项唤醒 worker 执行 FlushPendingClears）
        if (!channel.Writer.TryWrite(new CacheWriteItem(string.Empty, 0, 0, 0, [], -1)))
        {
            DecrementPending();
            FlushPendingClears();
        }

        return tcs.Task;
    }

    /// <summary>停止写盘线程并限时等待退出（App.OnExit 调用，绝不长时间阻塞关机）。</summary>
    public static void Stop(int timeoutMs = 500)
    {
        Thread? worker;
        CancellationTokenSource? cts;

        lock (LifecycleGate)
        {
            _stopped = true;
            _channel?.Writer.TryComplete();
            cts = _cts;
            worker = _worker;
            _channel = null;
            _cts = null;
            _worker = null;
        }

        try { cts?.Cancel(); } catch { /* 忽略 */ }
        if (worker is not null && worker.IsAlive)
        {
            try { worker.Join(Math.Clamp(timeoutMs, 50, 5000)); } catch { /* 忽略 */ }
        }

        try { cts?.Dispose(); } catch { /* 忽略 */ }
        FlushPendingClears();
        Interlocked.Exchange(ref _pendingCount, 0);
        IdleEvent.Set();
    }

    /// <summary>等待已入队写盘任务全部落盘（供单元测试确定性断言使用）。</summary>
    internal static bool WaitUntilIdle(int timeoutMs = 5000)
    {
        if (PendingCount == 0) return true;
        return IdleEvent.Wait(Math.Max(10, timeoutMs));
    }

    /// <summary>重置停止标记（仅供测试隔离场景）。</summary>
    internal static void ResetForTests()
    {
        Stop(500);
        lock (LifecycleGate)
        {
            _stopped = false;
        }
    }

    private static Channel<CacheWriteItem>? EnsureStarted()
    {
        if (_stopped) return null;

        lock (LifecycleGate)
        {
            if (_stopped) return null;
            if (_channel is not null) return _channel;

            var channel = Channel.CreateBounded<CacheWriteItem>(
                new BoundedChannelOptions(QueueCapacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                    SingleWriter = false,
                },
                static _ => DecrementPending());

            var cts = new CancellationTokenSource();
            var thread = new Thread(() => RunWorker(channel.Reader, cts.Token))
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "FH6-ThumbCacheWriter",
            };

            _channel = channel;
            _cts = cts;
            _worker = thread;
            thread.Start();
            return channel;
        }
    }

    private static void RunWorker(ChannelReader<CacheWriteItem> reader, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!reader.WaitToReadAsync(ct).AsTask().GetAwaiter().GetResult())
                    break;

                while (!ct.IsCancellationRequested && reader.TryRead(out var item))
                {
                    try
                    {
                        if (item.Generation >= 0 && item.Generation >= Volatile.Read(ref _clearGeneration))
                            ThumbnailCache.StorePixels(item.Key, item.Width, item.Height, item.Stride, item.Pixels);
                    }
                    catch (Exception)
                    {
                        // 单张落盘失败不影响队列消费
                    }
                    finally
                    {
                        DecrementPending();
                    }

                    FlushPendingClears();
                }

                FlushPendingClears();
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出
        }
        catch (Exception)
        {
            // 后台写盘线程静默收敛
        }
        finally
        {
            // 退出时排空残留项计数，避免 IdleEvent 永久阻塞
            while (reader.TryRead(out _))
                DecrementPending();
            FlushPendingClears();
            if (Volatile.Read(ref _pendingCount) <= 0)
                IdleEvent.Set();
        }
    }

    private static void FlushPendingClears()
    {
        List<TaskCompletionSource>? waiters = null;
        lock (LifecycleGate)
        {
            if (PendingClears.Count == 0) return;
            waiters = [.. PendingClears];
            PendingClears.Clear();
        }

        try
        {
            ThumbnailCache.Clear();
        }
        finally
        {
            foreach (var tcs in waiters)
                tcs.TrySetResult();
        }
    }

    private static void DecrementPending()
    {
        if (Interlocked.Decrement(ref _pendingCount) <= 0)
        {
            Interlocked.Exchange(ref _pendingCount, 0);
            IdleEvent.Set();
        }
    }
}
