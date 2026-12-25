using System.Diagnostics;
using SkiaSharp;

namespace FH6Manager.App.Hud.Obs;

/// <summary>
/// 单频道帧推送器：渲染线程只做一次内存拷贝到 Ping-Pong 复用缓冲（无每帧 LOH 分配），
/// 后台单线程按 TargetFps 编码 WebP 并广播最新帧；无人订阅时零拷贝零编码。
/// </summary>
internal sealed class ObsFramePusher : IDisposable
{
    private readonly string _channel;
    private readonly ObsStreamServer _server;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;

    // Ping-Pong 双缓冲：避免每帧分配几百 KB 数组触发 LOH GC。
    private byte[] _writeBuf = [];
    private byte[] _encodeBuf = [];
    private int _pendingWidth;
    private int _pendingHeight;
    private int _pendingRowBytes;
    private bool _hasPending;
    private long _lastSubmitTicks;
    private volatile bool _disposed;

    public int TargetFps { get; set; } = 30;
    public int WebpQuality { get; set; } = 85;

    public ObsFramePusher(string channel, ObsStreamServer server)
    {
        _channel = channel;
        _server = server;
        _worker = Task.Run(EncodeLoopAsync);
    }

    /// <summary>由渲染线程在 HudSurface 绘制完成后、Unlock 之前调用；无人订阅或未到帧间隔时立即返回。</summary>
    public unsafe void TrySubmit(IntPtr bgraPixels, int width, int height, int rowBytes)
    {
        if (_disposed || bgraPixels == IntPtr.Zero || width <= 0 || height <= 0 || rowBytes < width * 4)
            return;
        if (!_server.HasSubscribers(_channel))
            return;

        var now = Stopwatch.GetTimestamp();
        var minMs = 1000.0 / Math.Clamp(TargetFps, 10, 60);
        if (_lastSubmitTicks != 0 && Stopwatch.GetElapsedTime(_lastSubmitTicks, now).TotalMilliseconds < minMs)
            return;

        _lastSubmitTicks = now;
        var byteCount = rowBytes * height;

        lock (_gate)
        {
            if (_writeBuf.Length < byteCount)
                _writeBuf = new byte[byteCount];

            fixed (byte* dst = _writeBuf)
                Buffer.MemoryCopy((void*)bgraPixels, dst, _writeBuf.Length, byteCount);

            _pendingWidth = width;
            _pendingHeight = height;
            _pendingRowBytes = rowBytes;
            _hasPending = true;
        }

        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* 已有待处理信号：最新帧覆盖即可 */ }
    }

    private async Task EncodeLoopAsync()
    {
        var token = _cts.Token;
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

            int width, height, rowBytes;
            lock (_gate)
            {
                if (!_hasPending) continue;

                (_writeBuf, _encodeBuf) = (_encodeBuf, _writeBuf); // 交换缓冲，零拷贝
                width = _pendingWidth;
                height = _pendingHeight;
                rowBytes = _pendingRowBytes;
                _hasPending = false;
            }

            if (!_server.HasSubscribers(_channel)) continue;

            try
            {
                using var data = EncodeWebp(_encodeBuf, width, height, rowBytes, Math.Clamp(WebpQuality, 1, 100));
                if (data is null || data.Size == 0) continue;

                var bytes = data.AsSpan().ToArray();
                await _server.BroadcastAsync(_channel, bytes, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // 单帧编码/发送失败不终止后台线程
            }
        }
    }

    private static unsafe SKData? EncodeWebp(byte[] bgra, int width, int height, int rowBytes, int quality)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        fixed (byte* ptr = bgra)
        {
            using var pixmap = new SKPixmap(info, (IntPtr)ptr, rowBytes);
            using var image = SKImage.FromPixels(pixmap);
            return image?.Encode(SKEncodedImageFormat.Webp, quality);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _cts.Cancel(); } catch { /* 忽略 */ }
        try { _signal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
        try { _worker.Wait(500); } catch { /* 退出时忽略超时 */ }
        _signal.Dispose();
        _cts.Dispose();
    }
}
