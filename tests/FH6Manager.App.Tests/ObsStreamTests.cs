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
}
