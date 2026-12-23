using System.Diagnostics;
using System.Net;
using FH6Manager.Core.Telemetry;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class TelemetryListenerTests
{
    [Fact]
    public void StopReturnsWithoutBlockingOnReceiveLoop()
    {
        // 端口 0 让系统分配临时端口，避免与其他测试冲突。
        using var listener = new TelemetryListener(TelemetryParsers.FH6, IPAddress.Loopback, 0);
        var failed = 0;
        listener.ListenFailed += _ => Interlocked.Increment(ref failed);
        listener.Start();
        Assert.True(listener.IsRunning);

        var sw = Stopwatch.StartNew();
        listener.Stop();
        sw.Stop();
        Thread.Sleep(150);

        Assert.False(listener.IsRunning);
        Assert.True(sw.ElapsedMilliseconds < 500, $"Stop 阻塞了 {sw.ElapsedMilliseconds} ms");
        Assert.Equal(0, failed); // 主动 Stop 不应误报 ListenFailed
    }
}
