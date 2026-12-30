using System.Diagnostics;
using System.IO;
using SkiaSharp;

namespace FH6Manager.App.Hud.Obs;

/// <summary>
/// 单频道帧推送器：渲染线程只做一次内存拷贝到 Ping-Pong 复用缓冲（无每帧 LOH 分配），
/// 后台单线程按 TargetFps 编码极速无损 PNG（FilterFlags.None + zLibLevel=1）并广播最新帧；无人订阅时零拷贝零编码。
/// </summary>
internal sealed class ObsFramePusher : IDisposable
{
    private static readonly SKPngEncoderOptions LosslessPngOptions = new(SKPngEncoderFilterFlags.None, zLibLevel: 1);

    private readonly string _channel;
    private readonly ObsStreamServer _server;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _token;
    private readonly Task _worker;
    private int _syncPrimitivesDisposed;

    // 预编码 1x1 全透明无损 PNG，用于 HUD 隐藏时向 OBS 推送清屏帧。
    private static readonly byte[] TransparentPng = CreateTransparentPng();

    // Ping-Pong 双缓冲 + 复用托管编码输出流：避免每帧分配几百 KB 数组与原生堆二次拷贝。
    private byte[] _writeBuf = [];
    private byte[] _encodeBuf = [];
    private readonly MemoryStream _encodeStream = new(64 * 1024);
    private int _pendingWidth;
    private int _pendingHeight;
    private int _pendingRowBytes;
    private bool _hasPending;
    private bool _pendingClear;
    private volatile bool _disposed;

    public int TargetFps { get; set; } = 30;

    public ObsFramePusher(string channel, ObsStreamServer server)
    {
        _channel = channel;
        _server = server;
        _token = _cts.Token;
        _worker = Task.Run(EncodeLoopAsync);
    }

    /// <summary>由渲染线程在 HudSurface 绘制完成后、Unlock 之前调用；无人订阅时立即返回，有订阅时写入最新槽位由后台线程按 TargetFps 节流发出。</summary>
    public unsafe void TrySubmit(IntPtr bgraPixels, int width, int height, int rowBytes)
    {
        if (_disposed || bgraPixels == IntPtr.Zero || width <= 0 || height <= 0 || rowBytes < width * 4)
            return;
        if (!_server.HasSubscribers(_channel))
            return;

        var byteCount = rowBytes * height;

        lock (_gate)
        {
            if (_disposed) return;

            if (_writeBuf.Length < byteCount)
                _writeBuf = new byte[byteCount];

            fixed (byte* dst = _writeBuf)
                Buffer.MemoryCopy((void*)bgraPixels, dst, _writeBuf.Length, byteCount);

            _pendingWidth = width;
            _pendingHeight = height;
            _pendingRowBytes = rowBytes;
            _hasPending = true;
            _pendingClear = false;

            try { _signal.Release(); }
            catch (SemaphoreFullException) { /* 已有待处理信号：最新帧覆盖即可 */ }
            catch (ObjectDisposedException) { /* 停机竞态忽略 */ }
        }
    }

    /// <summary>HUD 隐藏时立即推送一帧 1×1 全透明清屏帧（不受帧率节流限制，并与普通帧严格保序）。</summary>
    public void SubmitClear()
    {
        if (_disposed || !_server.HasSubscribers(_channel))
            return;

        lock (_gate)
        {
            if (_disposed) return;

            _hasPending = false;
            _pendingClear = true;

            try { _signal.Release(); }
            catch (SemaphoreFullException) { /* 已有待处理信号 */ }
            catch (ObjectDisposedException) { /* 停机竞态忽略 */ }
        }
    }

    private async Task EncodeLoopAsync()
    {
        var token = _token;
        long lastFrameStartTicks = 0;

        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await _signal.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                while (!token.IsCancellationRequested)
                {
                    int width = 0, height = 0, rowBytes = 0;
                    var sendClear = false;
                    var waitMs = 0;

                    lock (_gate)
                    {
                        if (_pendingClear)
                        {
                            sendClear = true;
                            _pendingClear = false;
                        }
                        else if (_hasPending)
                        {
                            var minMs = 1000.0 / Math.Clamp(TargetFps, 10, 60);
                            if (lastFrameStartTicks != 0)
                            {
                                var elapsed = Stopwatch.GetElapsedTime(lastFrameStartTicks).TotalMilliseconds;
                                if (elapsed < minMs)
                                    waitMs = (int)Math.Ceiling(minMs - elapsed);
                            }

                            if (waitMs == 0)
                            {
                                (_writeBuf, _encodeBuf) = (_encodeBuf, _writeBuf); // 交换缓冲，零拷贝
                                width = _pendingWidth;
                                height = _pendingHeight;
                                rowBytes = _pendingRowBytes;
                                _hasPending = false;
                            }
                        }
                        else
                        {
                            break;
                        }
                    }

                    if (waitMs > 0)
                    {
                        // 节流等待期间若收到 SubmitClear() 唤醒信号，立即打断等待优先发送清屏帧。
                        try
                        {
                            await _signal.WaitAsync(waitMs, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                        catch (ObjectDisposedException)
                        {
                            return;
                        }
                        continue;
                    }

                    if (!_server.HasSubscribers(_channel)) break;

                    try
                    {
                        if (sendClear)
                        {
                            if (TransparentPng.Length > 0)
                                await _server.BroadcastAsync(_channel, TransparentPng, token).ConfigureAwait(false);
                            lastFrameStartTicks = 0;
                            continue;
                        }

                        lastFrameStartTicks = Stopwatch.GetTimestamp();
                        var size = EncodeLosslessPng(_encodeBuf, width, height, rowBytes);
                        if (size <= 0) continue;

                        await _server.BroadcastAsync(_channel, _encodeStream.GetBuffer().AsMemory(0, size), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        // 单帧编码/发送失败不终止后台线程
                    }
                }
            }
        }
        finally
        {
            if (_disposed)
                DisposeSyncPrimitivesOnce();
        }
    }

    private unsafe int EncodeLosslessPng(byte[] bgra, int width, int height, int rowBytes)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _encodeStream.SetLength(0);
        fixed (byte* ptr = bgra)
        {
            using var pixmap = new SKPixmap(info, (IntPtr)ptr, rowBytes);
            using var wstream = new SKManagedWStream(_encodeStream);
            if (!pixmap.Encode(wstream, LosslessPngOptions))
                return 0;

            return (int)_encodeStream.Length;
        }
    }

    private static byte[] CreateTransparentPng()
    {
        var info = new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null) return [];
        surface.Canvas.Clear(SKColors.Transparent);
        using var pixmap = surface.PeekPixels();
        if (pixmap is null) return [];
        using var wstream = new SKDynamicMemoryWStream();
        if (!pixmap.Encode(wstream, LosslessPngOptions)) return [];
        using var data = wstream.DetachAsData();
        return data.ToArray();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        try { _cts.Cancel(); } catch { /* 忽略 */ }
        try { _signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
        try { _worker.Wait(500); } catch { /* 退出时忽略超时 */ }
        if (_worker.IsCompleted)
            DisposeSyncPrimitivesOnce();
    }

    private void DisposeSyncPrimitivesOnce()
    {
        if (Interlocked.Exchange(ref _syncPrimitivesDisposed, 1) != 0) return;
        lock (_gate)
        {
            try { _signal.Dispose(); } catch { /* 忽略 */ }
        }
        try { _cts.Dispose(); } catch { /* 忽略 */ }
        try { _encodeStream.Dispose(); } catch { /* 忽略 */ }
    }
}
