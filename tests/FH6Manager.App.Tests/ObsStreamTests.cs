using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using FH6Manager.App.Hud.Obs;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class ObsStreamTests
{
    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
            await Task.Delay(20);
        Assert.True(condition(), "条件等待超时");
    }

    [Fact]
    public async Task ServesHtmlAndBroadcastsBinaryFramesOnChannel()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        var port = server.Port;
        Assert.True(port > 0);
        Assert.True(server.IsRunning);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var html = await http.GetStringAsync($"http://127.0.0.1:{port}/hud");
        Assert.Contains("createImageBitmap", html);
        Assert.Contains("alpha: true", html);
        Assert.Contains("new WebSocket(`ws://${location.host}/ws/${ch}`)", html);
        Assert.Contains("background: transparent", html);
        var notFound = await http.GetAsync($"http://127.0.0.1:{port}/unknown");
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);

        Assert.False(server.HasSubscribers("hud"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));
        Assert.False(server.HasSubscribers("gforce"));
        Assert.Equal(1, server.TotalConnections);

        var payload = new byte[] { 1, 2, 3, 4, 5 };
        await server.BroadcastAsync("hud", payload, cts.Token);

        var buffer = new byte[64];
        var received = await ws.ReceiveAsync(buffer, cts.Token);
        Assert.Equal(WebSocketMessageType.Binary, received.MessageType);
        Assert.Equal(payload, buffer.AsSpan(0, received.Count).ToArray());

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);

        server.Stop();
        Assert.False(server.IsRunning);

        // 退出后回环端口立即释放，可重新绑定。
        var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
        probe.Stop();
    }

    [Fact]
    public async Task FramePusherEncodesPremultipliedBgraAsWebpAndBroadcasts()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));

        using var pusher = new ObsFramePusher("hud", server) { TargetFps = 60, WebpQuality = 85 };
        const int width = 8;
        const int height = 6;
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            bgra[i * 4 + 0] = 0;     // B
            bgra[i * 4 + 1] = 0;     // G
            bgra[i * 4 + 2] = 255;   // R
            bgra[i * 4 + 3] = 255;   // A (opaque)
        }

        // 透明与半透明 Alpha 也必须经 WebP 保留（OBS 透明边缘关键）。
        Array.Clear(bgra, 1 * 4, 4);                    // 像素 (1,0) 全透明
        bgra[2 * 4 + 0] = 0; bgra[2 * 4 + 1] = 0;       // 像素 (2,0) 半透明预乘红
        bgra[2 * 4 + 2] = 128; bgra[2 * 4 + 3] = 128;

        var pointer = Marshal.AllocHGlobal(bgra.Length);
        try
        {
            Marshal.Copy(bgra, 0, pointer, bgra.Length);
            pusher.TrySubmit(pointer, width, height, width * 4);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }

        var receiveBuffer = new byte[128 * 1024];
        var received = await ws.ReceiveAsync(receiveBuffer, cts.Token);
        Assert.Equal(WebSocketMessageType.Binary, received.MessageType);
        Assert.True(received.Count > 0);

        using var bitmap = SKBitmap.Decode(receiveBuffer.AsSpan(0, received.Count).ToArray());
        Assert.NotNull(bitmap);
        Assert.Equal(width, bitmap.Width);
        Assert.Equal(height, bitmap.Height);
        var pixel = bitmap.GetPixel(0, 0);
        Assert.Equal(255, pixel.Red);
        Assert.Equal(255, pixel.Alpha);
        Assert.Equal(0, bitmap.GetPixel(1, 0).Alpha);
        Assert.InRange(bitmap.GetPixel(2, 0).Alpha, 126, 130);

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);
    }

    [Fact]
    public async Task FramePusherSubmitClearBroadcastsTransparentWebpAndDisposeIsRaceSafe()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));

        var pusher = new ObsFramePusher("hud", server) { TargetFps = 60, WebpQuality = 85 };
        pusher.SubmitClear();

        var receiveBuffer = new byte[16 * 1024];
        var received = await ws.ReceiveAsync(receiveBuffer, cts.Token);
        Assert.Equal(WebSocketMessageType.Binary, received.MessageType);
        Assert.True(received.Count > 0);

        using var bitmap = SKBitmap.Decode(receiveBuffer.AsSpan(0, received.Count).ToArray());
        Assert.NotNull(bitmap);
        Assert.Equal(1, bitmap.Width);
        Assert.Equal(1, bitmap.Height);
        Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);

        // Dispose 与并发 TrySubmit / SubmitClear 竞态不得抛出 ObjectDisposedException
        var bgra = new byte[4 * 4 * 4];
        var ptr = Marshal.AllocHGlobal(bgra.Length);
        try
        {
            var submitTask = Task.Run(() =>
            {
                for (var i = 0; i < 200; i++)
                {
                    pusher.TrySubmit(ptr, 4, 4, 16);
                    pusher.SubmitClear();
                }
            });
            await Task.Delay(5);
            pusher.Dispose();
            await submitTask;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);
    }

    private static IntPtr AllocSolidBgra(int width, int height, byte b, byte g, byte r, byte a)
    {
        var buf = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            buf[i * 4 + 0] = b;
            buf[i * 4 + 1] = g;
            buf[i * 4 + 2] = r;
            buf[i * 4 + 3] = a;
        }
        var ptr = Marshal.AllocHGlobal(buf.Length);
        Marshal.Copy(buf, 0, ptr, buf.Length);
        return ptr;
    }

    [Fact]
    public async Task FinalStaticFrameAndImmediateClearAreNeverDroppedUnderRateLimit()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));

        using var pusher = new ObsFramePusher("hud", server) { TargetFps = 30, WebpQuality = 90 };
        var redPtr = AllocSolidBgra(8, 8, b: 0, g: 0, r: 255, a: 255);
        var bluePtr = AllocSolidBgra(8, 8, b: 255, g: 0, r: 0, a: 255);
        try
        {
            // 模拟 60Hz 连续提交两帧（间隔 10ms）后静止
            pusher.TrySubmit(redPtr, 8, 8, 32);
            await Task.Delay(10, cts.Token);
            pusher.TrySubmit(bluePtr, 8, 8, 32);

            var buf = new byte[64 * 1024];
            SKColor lastPixel = default;
            var sawBlue = false;
            var deadline = Environment.TickCount64 + 3000;
            while (!sawBlue && Environment.TickCount64 < deadline)
            {
                var recv = await ws.ReceiveAsync(buf, cts.Token);
                using var bmp = SKBitmap.Decode(buf.AsSpan(0, recv.Count).ToArray());
                Assert.NotNull(bmp);
                lastPixel = bmp!.GetPixel(0, 0);
                if (lastPixel.Blue > 200 && lastPixel.Red < 50) sawBlue = true;
            }
            Assert.True(sawBlue, $"30Hz 节流下末帧蓝色静止画面被吞掉，最后像素={lastPixel}");

            // 紧随发送普通帧 + SubmitClear()，最终帧必为 1x1 全透明 WebP
            pusher.TrySubmit(redPtr, 8, 8, 32);
            pusher.SubmitClear();

            var sawClear = false;
            deadline = Environment.TickCount64 + 3000;
            while (!sawClear && Environment.TickCount64 < deadline)
            {
                var recv = await ws.ReceiveAsync(buf, cts.Token);
                using var bmp = SKBitmap.Decode(buf.AsSpan(0, recv.Count).ToArray());
                Assert.NotNull(bmp);
                if (bmp!.Width == 1 && bmp.Height == 1 && bmp.GetPixel(0, 0).Alpha == 0)
                    sawClear = true;
            }
            Assert.True(sawClear, "SubmitClear 1x1 透明清屏帧未到达客户端");
        }
        finally
        {
            Marshal.FreeHGlobal(redPtr);
            Marshal.FreeHGlobal(bluePtr);
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);
    }

    [Fact]
    public async Task SecondSubscriberReceivesInitialFrameWhileStatic()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        // 1) 非法跨域 Origin 必须被拒绝（403）
        using (var evilWs = new ClientWebSocket())
        {
            evilWs.Options.SetRequestHeader("Origin", "https://evil.example");
            await Assert.ThrowsAnyAsync<WebSocketException>(() =>
                evilWs.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token));
        }
        Assert.Equal(0, server.TotalConnections);

        // 2) 第 1 个客户端接入
        using var ws1 = new ClientWebSocket();
        ws1.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Port}");
        await ws1.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));
        var epoch1 = server.GetSubscriberEpoch("hud");
        Assert.True(epoch1 >= 1);

        // 3) 在第 1 个客户端在线且静止时，接入第 2 个客户端：Epoch 递增以触发补发首帧
        using var ws2 = new ClientWebSocket();
        await ws2.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.TotalConnections == 2);
        var epoch2 = server.GetSubscriberEpoch("hud");
        Assert.True(epoch2 > epoch1);

        var initialPayload = new byte[] { 0x52, 0x49, 0x46, 0x46, 0x42 };
        await server.BroadcastAsync("hud", initialPayload, cts.Token);

        var buf = new byte[64];
        var recv2 = await ws2.ReceiveAsync(buf, cts.Token);
        Assert.Equal(initialPayload, buf.AsSpan(0, recv2.Count).ToArray());

        await ws1.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await ws2.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);
    }
}
