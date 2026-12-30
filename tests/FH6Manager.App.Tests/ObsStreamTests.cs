using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using FH6Manager.App.Hud;
using FH6Manager.App.Hud.Obs;
using FH6Manager.App.Services;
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
        Assert.Contains("imageSmoothingEnabled = true", html);
        Assert.Contains("imageSmoothingQuality = 'high'", html);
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

    private static async Task<byte[]> ReceiveBinaryMessageAsync(ClientWebSocket ws, CancellationToken token)
    {
        var chunk = new byte[64 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(chunk, token);
            Assert.Equal(WebSocketMessageType.Binary, result.MessageType);
            ms.Write(chunk, 0, result.Count);
            if (result.EndOfMessage)
                return ms.ToArray();
        }
    }

    [Fact]
    public async Task FramePusherEncodesPremultipliedBgraAsLosslessPngWithExactRgbAndAlpha()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));

        using var pusher = new ObsFramePusher("hud", server) { TargetFps = 60 };
        const int width = 8;
        const int height = 4;
        var bgra = new byte[width * height * 4];

        static void SetPixel(byte[] buf, int w, int x, int y, byte r, byte g, byte b, byte a)
        {
            var off = (y * w + x) * 4;
            buf[off + 0] = b;
            buf[off + 1] = g;
            buf[off + 2] = r;
            buf[off + 3] = a;
        }

        // 相邻高饱和红/青/电光蓝/透明/半透明像素：无损 PNG 必须 100% 精确还原，零 YUV 4:2:0 色度串扰。
        for (var y = 0; y < height; y++)
        {
            SetPixel(bgra, width, 0, y, 255, 0, 0, 255);     // 纯红
            SetPixel(bgra, width, 1, y, 0, 255, 255, 255);   // 纯青（紧邻纯红）
            SetPixel(bgra, width, 2, y, 0, 110, 255, 255);   // 电光蓝
            SetPixel(bgra, width, 3, y, 255, 30, 38, 255);   // 红线红
            SetPixel(bgra, width, 4, y, 0, 0, 0, 0);         // 全透明
            SetPixel(bgra, width, 5, y, 128, 0, 0, 128);     // 50% 预乘红
            SetPixel(bgra, width, 6, y, 0, 128, 128, 128);   // 50% 预乘青
            SetPixel(bgra, width, 7, y, 255, 255, 255, 255); // 纯白
        }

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

        var payload = await ReceiveBinaryMessageAsync(ws, cts.Token);
        Assert.True(payload.Length > 8);
        // PNG 魔数签名
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, payload[..8]);

        using var bitmap = SKBitmap.Decode(payload);
        Assert.NotNull(bitmap);
        Assert.Equal(width, bitmap.Width);
        Assert.Equal(height, bitmap.Height);

        // 逐像素验证完全无损（0 误差）
        Assert.Equal(new SKColor(255, 0, 0, 255), bitmap.GetPixel(0, 0));
        Assert.Equal(new SKColor(0, 255, 255, 255), bitmap.GetPixel(1, 0));
        Assert.Equal(new SKColor(0, 110, 255, 255), bitmap.GetPixel(2, 0));
        Assert.Equal(new SKColor(255, 30, 38, 255), bitmap.GetPixel(3, 0));
        Assert.Equal(0, bitmap.GetPixel(4, 0).Alpha);

        var semiRed = bitmap.GetPixel(5, 0);
        Assert.Equal(128, semiRed.Alpha);
        Assert.Equal(255, semiRed.Red);
        Assert.Equal(0, semiRed.Green);
        Assert.Equal(0, semiRed.Blue);

        var semiCyan = bitmap.GetPixel(6, 0);
        Assert.Equal(128, semiCyan.Alpha);
        Assert.Equal(0, semiCyan.Red);
        Assert.Equal(255, semiCyan.Green);
        Assert.Equal(255, semiCyan.Blue);

        Assert.Equal(new SKColor(255, 255, 255, 255), bitmap.GetPixel(7, 0));

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);
    }

    [Fact]
    public async Task FramePusherSubmitClearBroadcastsTransparentPngAndDisposeIsRaceSafe()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));

        var pusher = new ObsFramePusher("hud", server) { TargetFps = 60 };
        pusher.SubmitClear();

        var payload = await ReceiveBinaryMessageAsync(ws, cts.Token);
        Assert.True(payload.Length > 8);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, payload[..8]);

        using var bitmap = SKBitmap.Decode(payload);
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

        using var pusher = new ObsFramePusher("hud", server) { TargetFps = 30 };
        var redPtr = AllocSolidBgra(8, 8, b: 0, g: 0, r: 255, a: 255);
        var bluePtr = AllocSolidBgra(8, 8, b: 255, g: 0, r: 0, a: 255);
        try
        {
            // 模拟 60Hz 连续提交两帧（间隔 10ms）后静止
            pusher.TrySubmit(redPtr, 8, 8, 32);
            await Task.Delay(10, cts.Token);
            pusher.TrySubmit(bluePtr, 8, 8, 32);

            SKColor lastPixel = default;
            var sawBlue = false;
            var deadline = Environment.TickCount64 + 3000;
            while (!sawBlue && Environment.TickCount64 < deadline)
            {
                var frameBytes = await ReceiveBinaryMessageAsync(ws, cts.Token);
                using var bmp = SKBitmap.Decode(frameBytes);
                Assert.NotNull(bmp);
                lastPixel = bmp!.GetPixel(0, 0);
                if (lastPixel.Blue == 255 && lastPixel.Red == 0) sawBlue = true;
            }
            Assert.True(sawBlue, $"30Hz 节流下末帧蓝色静止画面被吞掉，最后像素={lastPixel}");

            // 紧随发送普通帧 + SubmitClear()，最终帧必为 1x1 全透明 PNG
            pusher.TrySubmit(redPtr, 8, 8, 32);
            pusher.SubmitClear();

            var sawClear = false;
            deadline = Environment.TickCount64 + 3000;
            while (!sawClear && Environment.TickCount64 < deadline)
            {
                var frameBytes = await ReceiveBinaryMessageAsync(ws, cts.Token);
                using var bmp = SKBitmap.Decode(frameBytes);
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

    [Fact]
    public async Task HeadlessObsOffscreenRenderHonorsObsScaleIndependentOfDesktopScale()
    {
        using var server = new ObsStreamServer();
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}/ws/hud"), cts.Token);
        await WaitUntil(() => server.HasSubscribers("hud"));

        using var pusher = new ObsFramePusher("hud", server) { TargetFps = 60 };
        using var renderer = new HudFrameRenderer();
        renderer.SetObsPushers(pusher, null, null, null);

        var preset = HudPreset.Get("aero-curve"); // 620 × 124
        var presetSettings = new HudPresetSettings { Scale = 0.8, BackdropOpacity = 0.78 };
        var frame = HudPreview.CreateSampleFrame();

        // 桌面缩放仅 0.8 且无桌面窗口（1.0 DPI），OBS 2× 必须独立输出 1240 × 248
        renderer.RenderMain(null, in frame, preset, presetSettings, minRenderScale: 2);
        var png2x = await ReceiveBinaryMessageAsync(ws, cts.Token);
        using (var bmp2x = SKBitmap.Decode(png2x))
        {
            Assert.NotNull(bmp2x);
            Assert.Equal(1240, bmp2x!.Width);
            Assert.Equal(248, bmp2x.Height);
        }

        // 切换 OBS 3× 必须立即输出 1860 × 372
        await Task.Delay(30, cts.Token);
        renderer.RenderMain(null, in frame, preset, presetSettings, minRenderScale: 3);
        var png3x = await ReceiveBinaryMessageAsync(ws, cts.Token);
        using (var bmp3x = SKBitmap.Decode(png3x))
        {
            Assert.NotNull(bmp3x);
            Assert.Equal(1860, bmp3x!.Width);
            Assert.Equal(372, bmp3x.Height);
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", cts.Token);
        await WaitUntil(() => server.TotalConnections == 0);
    }

    [Fact]
    public void HudSettingsObsScaleDefaultsTo2AndClampsInvalidValues()
    {
        var defaults = new HudSettings();
        Assert.Equal(2, defaults.ObsScale);
        Assert.Equal(2, defaults.ClampedObsScale);

        foreach (var valid in new[] { 1, 2, 3 })
        {
            var s = new HudSettings { ObsScale = valid };
            Assert.Equal(valid, s.ClampedObsScale);
        }

        foreach (var invalid in new[] { -1, 0, 4, 99 })
        {
            var s = new HudSettings { ObsScale = invalid };
            Assert.Equal(2, s.ClampedObsScale);
        }

        // JSON 持久化往返：保存 obsScale 且不写出 JsonIgnore 的 clampedObsScale；旧版缺失字段默认 2
        var dir = Path.Combine(Path.GetTempPath(), "fh6obs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            var file = new SettingsFile(path);
            var app = new AppSettings();
            app.Hud.ObsScale = 3;
            Assert.True(file.Save(app));

            var raw = File.ReadAllText(path);
            Assert.Contains("\"obsScale\": 3", raw);
            Assert.DoesNotContain("clampedObsScale", raw, StringComparison.OrdinalIgnoreCase);

            var reloaded = file.Load();
            Assert.Equal(3, reloaded.Hud.ObsScale);
            Assert.Equal(3, reloaded.Hud.ClampedObsScale);

            // 旧版设置文件未包含 obsScale 时自动默认为 2
            File.WriteAllText(path, "{\"theme\":\"Dark\",\"hud\":{\"obsEnabled\":true,\"obsPort\":18560,\"obsFps\":60}}");
            var legacy = file.Load();
            Assert.Equal(2, legacy.Hud.ObsScale);
            Assert.Equal(2, legacy.Hud.ClampedObsScale);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PusherDisposeReturnsPromptlyWhenSlowClientBlocksSendWithoutUnobservedExceptions()
    {
        using var server = new ObsStreamServer { SendTimeoutMs = 2000 };
        server.Start(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // 构造一个完成 WebSocket 握手但完全不读取的慢速客户端，并把内核接收缓冲缩到最小，使发送端容易阻塞。
        using var rawTcp = new TcpClient();
        rawTcp.ReceiveBufferSize = 1024;
        await rawTcp.ConnectAsync(IPAddress.Loopback, server.Port, cts.Token);
        using var netStream = rawTcp.GetStream();

        var req = "GET /ws/hud HTTP/1.1\r\n" +
                  $"Host: 127.0.0.1:{server.Port}\r\n" +
                  "Upgrade: websocket\r\n" +
                  "Connection: Upgrade\r\n" +
                  "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
                  "Sec-WebSocket-Version: 13\r\n\r\n";
        await netStream.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
        await netStream.FlushAsync(cts.Token);

        var respBuf = new byte[512];
        var respLen = await netStream.ReadAsync(respBuf, cts.Token);
        Assert.Contains("101 Switching Protocols", Encoding.ASCII.GetString(respBuf, 0, respLen));
        await WaitUntil(() => server.HasSubscribers("hud"));

        var unobserved = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            lock (unobserved) unobserved.Add(e.Exception);
            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += handler;

        // 生成 640×360 随机噪声图（PNG 不可高压缩，单帧约 400KB+），迅速塞满 TCP 缓冲触发阻塞发送。
        const int w = 640;
        const int h = 360;
        var noise = new byte[w * h * 4];
        new Random(1234).NextBytes(noise);
        var ptr = Marshal.AllocHGlobal(noise.Length);
        try
        {
            Marshal.Copy(noise, 0, ptr, noise.Length);
            var pusher = new ObsFramePusher("hud", server) { TargetFps = 60 };

            for (var i = 0; i < 6; i++)
            {
                pusher.TrySubmit(ptr, w, h, w * 4);
                await Task.Delay(15, cts.Token);
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            pusher.Dispose();
            sw.Stop();

            // SendOneAsync 必须响应 pusher 的 cancellationToken，Dispose 应在远低于 1000ms 内返回。
            Assert.True(sw.ElapsedMilliseconds < 400, $"ObsFramePusher.Dispose blocked too long: {sw.ElapsedMilliseconds}ms");
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
            await Task.Delay(50);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            TaskScheduler.UnobservedTaskException -= handler;
        }

        Assert.Empty(unobserved);
    }
}
