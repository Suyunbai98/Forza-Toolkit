using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FH6Manager.App.Controls;
using FH6Manager.App.Services;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

[Collection("ThumbnailCache")]
public sealed class ThumbnailLoaderAndCrashLogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6v109_" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _cacheFilesToClean = [];

    public ThumbnailLoaderAndCrashLogTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void RejectsFileLargerThan32MbWithoutThrowing()
    {
        var huge = Path.Combine(_root, "oversize.png");
        using (var fs = File.Create(huge))
        {
            fs.SetLength(ThumbnailLoader.MaxSourceFileBytes + 1);
        }

        var result = ThumbnailLoader.Load(huge, maxWidth: 320);
        Assert.Null(result);
    }

    [Fact]
    public void RejectsOversizedPngAndWebpAtHeaderCheck()
    {
        // 1) 真实编码的 4097x1 PNG（超出 DefaultMaxEdge=4096）
        var widePng = Path.Combine(_root, "wide.png");
        WriteSolidImage(widePng, 4097, 1, SKEncodedImageFormat.Png);
        Assert.Null(ThumbnailLoader.Load(widePng, maxWidth: 320, useCache: false));

        // 放宽到大图查看器上限（8192 / 33 MP）后同一张 4097x1 图应可正常解码
        var viewerDecoded = ThumbnailLoader.Load(
            widePng,
            maxWidth: 640,
            maxEdge: ThumbnailLoader.ViewerMaxEdge,
            maxPixels: ThumbnailLoader.ViewerMaxPixels,
            useCache: false);
        Assert.NotNull(viewerDecoded);
        Assert.True(viewerDecoded!.IsFrozen);
        Assert.Equal(640, viewerDecoded.PixelWidth);

        // 2) 真实编码的 4097x1 WebP（超出 DefaultMaxEdge=4096）
        var wideWebp = Path.Combine(_root, "wide.webp");
        WriteSolidImage(wideWebp, 4097, 1, SKEncodedImageFormat.Webp);
        Assert.Null(ThumbnailLoader.Load(wideWebp, maxWidth: 320, useCache: false));

        // 3) 伪造 5000x5000 IHDR 头的极小 PNG（声称 25 MP / ~100 MB BGRA，实际文件不足 100 字节），必须在 SKCodec 头校验被拒
        var fake5kPng = BuildPatchedDimensionPng(5000, 5000);
        Assert.Null(ThumbnailLoader.LoadBytes(fake5kPng, maxWidth: 320));

        // 4) 单边在 8192 内但总像素 4096x4097 超过 DefaultMaxPixels (16 MP)，同样在头校验被拒
        var fakeOverMpPng = BuildPatchedDimensionPng(4096, 4097);
        Assert.Null(ThumbnailLoader.LoadBytes(
            fakeOverMpPng,
            maxWidth: 320,
            maxEdge: ThumbnailLoader.ViewerMaxEdge,
            maxPixels: ThumbnailLoader.DefaultMaxPixels));
    }

    [Fact]
    public async Task ConcurrentBackgroundColdDecodeReturnsFrozenBitmapSources()
    {
        const int count = 16;
        var files = new string[count];
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(_root, $"cold_{i:00}.png");
            WriteSolidImage(path, 256, 144, SKEncodedImageFormat.Png, new SKColor((byte)(20 + i * 12), 100, (byte)(240 - i * 10)));
            files[i] = path;
            TrackCacheKey(path, 128);
        }

        // 16 路并发后台冷解码（走磁盘缓存落盘 + BitmapImage 统一回读路径）
        var cachedResults = await Task.WhenAll(
            files.Select(path => Task.Run(() => ThumbnailLoader.Load(path, maxWidth: 128, useCache: true))));

        Assert.All(cachedResults, bmp =>
        {
            Assert.NotNull(bmp);
            Assert.True(bmp!.IsFrozen);
            Assert.Equal(128, bmp.PixelWidth);
            Assert.Equal(72, bmp.PixelHeight);
        });

        // 16 路并发后台无缓存冷解码（走纯托管 BitmapSource.Create + Freeze 回退路径，彻底验证无后台 WriteableBitmap 争抢）
        var directResults = await Task.WhenAll(
            files.Select(path => Task.Run(() => ThumbnailLoader.Load(path, maxWidth: 96, useCache: false))));

        Assert.All(directResults, bmp =>
        {
            Assert.NotNull(bmp);
            Assert.True(bmp!.IsFrozen);
            Assert.Equal(96, bmp.PixelWidth);
            Assert.Equal(54, bmp.PixelHeight);
        });
    }

    [Fact]
    public async Task BatchLoaderDispatchesPriorityAndRemainingCardsOnStaDispatcher()
    {
        // 35 张卡片 > FirstScreenCount (30)，同时覆盖首屏优先切片与剩余切片的批次回填。
        const int count = 35;
        var cards = new List<StubCard>(count);
        for (var i = 0; i < count; i++)
        {
            var path = Path.Combine(_root, $"batch_{i:00}.png");
            WriteSolidImage(path, 64, 36, SKEncodedImageFormat.Png, new SKColor(60, (byte)(50 + i * 5), 180));
            TrackCacheKey(path, 64);
            cards.Add(new StubCard(path));
        }

        await RunOnStaDispatcherAsync(async () =>
        {
            await ThumbnailBatchLoader.LoadAllAsync(
                cards,
                c => c.Path,
                (c, img) => c.Image = img,
                maxWidth: 64,
                CancellationToken.None);
        });

        Assert.All(cards, card =>
        {
            Assert.NotNull(card.Image);
            Assert.True(card.Image!.IsFrozen);
            Assert.Equal(64, card.Image.PixelWidth);
        });
    }

    [Fact]
    public void CrashLoggerWritesRotatesAt2MbAndIgnoresUnwritableTargets()
    {
        var logDir = Path.Combine(_root, "logs");
        var logPath = Path.Combine(logDir, "crash.log");

        // 1) 目录可写时成功落盘并包含完整上下文
        var ok = CrashLogger.TryLog("UnitTestSource", new InvalidOperationException("boom-v109"), logPath);
        Assert.True(ok);
        Assert.True(File.Exists(logPath));
        var content = File.ReadAllText(logPath, Encoding.UTF8);
        Assert.Contains("Timestamp :", content);
        Assert.Contains("Source    : UnitTestSource", content);
        Assert.Contains("Version   :", content);
        Assert.Contains("OS        :", content);
        Assert.Contains("System.InvalidOperationException", content);
        Assert.Contains("boom-v109", content);

        // 2) 超过 2 MB 自动轮转到 crash.log.1
        using (var fs = new FileStream(logPath, FileMode.Create, FileAccess.Write))
        {
            fs.SetLength(CrashLogger.MaxLogBytes);
        }

        var rotated = CrashLogger.TryLog("RotationCheck", new ArgumentException("after-rotate"), logPath);
        Assert.True(rotated);
        var backupPath = logPath + ".1";
        Assert.True(File.Exists(backupPath));
        Assert.Equal(CrashLogger.MaxLogBytes, new FileInfo(backupPath).Length);
        Assert.True(new FileInfo(logPath).Length < 64 * 1024);
        Assert.Contains("after-rotate", File.ReadAllText(logPath, Encoding.UTF8));

        // 3) 不可写路径（父路径与现有普通文件冲突 / 只读文件）绝不抛二次异常，安全返回 false
        var blockingFile = Path.Combine(_root, "not-a-directory");
        File.WriteAllText(blockingFile, "block");
        var blockedPath = Path.Combine(blockingFile, "crash.log");
        Assert.False(CrashLogger.TryLog("BlockedDir", new Exception("ignore"), blockedPath));

        var roPath = Path.Combine(logDir, "readonly.log");
        File.WriteAllText(roPath, "locked");
        File.SetAttributes(roPath, FileAttributes.ReadOnly);
        try
        {
            Assert.False(CrashLogger.TryLog("ReadOnlyFile", new Exception("ignore"), roPath));
        }
        finally
        {
            File.SetAttributes(roPath, FileAttributes.Normal);
        }
    }

    [Fact]
    public void ColdDecodeDirectMemoryReturnsFrozenAndAsyncWriterPersistsWithoutLocking()
    {
        var source = Path.Combine(_root, "direct_async.png");
        WriteSolidImage(source, 360, 202, SKEncodedImageFormat.Png, new SKColor(10, 180, 120));
        TrackCacheKey(source, 180);
        var cachePath = Path.Combine(ThumbnailCache.Root, ThumbnailCache.Key(source, 180) + ".png");

        // 1) 冷解码内存直出：立即返回 Frozen BitmapSource，cacheHit == false
        var cold = ThumbnailLoader.Load(source, out var hit1, maxWidth: 180, useCache: true);
        Assert.NotNull(cold);
        Assert.False(hit1);
        Assert.True(cold!.IsFrozen);
        Assert.Equal(180, cold.PixelWidth);

        // 2) 异步单线程写盘队列最终生成有效缓存 PNG
        Assert.True(ThumbnailCacheWriter.WaitUntilIdle(5000));
        Assert.True(File.Exists(cachePath));
        var cachedHeader = File.ReadAllBytes(cachePath);
        Assert.True(cachedHeader.Length > 8);
        Assert.Equal(0x89, cachedHeader[0]);
        Assert.Equal(0x50, cachedHeader[1]);

        // 3) 热缓存命中（cacheHit == true），且加载后立刻删除缓存文件绝不报文件锁异常
        var hot = ThumbnailLoader.Load(source, out var hit2, maxWidth: 180, useCache: true);
        Assert.NotNull(hot);
        Assert.True(hit2);
        Assert.True(hot!.IsFrozen);
        Assert.Equal(180, hot.PixelWidth);

        File.Delete(cachePath);
        Assert.False(File.Exists(cachePath));
    }

    [Fact]
    public void AsyncCacheWriterHandlesBackpressureBurstWithoutThrowingOrBlocking()
    {
        var pixels = new byte[16 * 16 * 4];
        Array.Fill(pixels, (byte)200);
        var keys = new List<string>(100);

        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            var key = "burst_" + Guid.NewGuid().ToString("N")[..12];
            keys.Add(key);
            _cacheFilesToClean.Add(Path.Combine(ThumbnailCache.Root, key + ".png"));
            ThumbnailCacheWriter.TryEnqueue(key, 16, 16, 16 * 4, pixels);
        }
        sw.Stop();

        // 100 次超容量（64）突发射入应瞬时非阻塞完成（DropOldest 背压）
        Assert.True(sw.ElapsedMilliseconds < 2000, $"TryEnqueue burst took {sw.ElapsedMilliseconds}ms");
        Assert.True(ThumbnailCacheWriter.WaitUntilIdle(10_000));
        // 至少有部分最新提交项成功落盘
        Assert.Contains(keys, k => File.Exists(Path.Combine(ThumbnailCache.Root, k + ".png")));
    }

    [Fact]
    public async Task BatchLoaderExitsPromptlyWhenCancelledUnderStalledUiDispatcher()
    {
        var cards = new List<StubCard>(6);
        for (var i = 0; i < 6; i++)
        {
            var path = Path.Combine(_root, $"cancel_{i}.png");
            WriteSolidImage(path, 64, 36, SKEncodedImageFormat.Png);
            TrackCacheKey(path, 64);
            cards.Add(new StubCard(path));
        }

        using var uiBlocked = new ManualResetEventSlim(false);
        using var releaseUi = new ManualResetEventSlim(false);
        Dispatcher? stalledDispatcher = null;
        using var dispatcherReady = new ManualResetEventSlim(false);

        var uiThread = new Thread(() =>
        {
            stalledDispatcher = Dispatcher.CurrentDispatcher;
            dispatcherReady.Set();
            stalledDispatcher.BeginInvoke(() =>
            {
                uiBlocked.Set();
                releaseUi.Wait(TimeSpan.FromSeconds(8));
                stalledDispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.IsBackground = true;
        uiThread.Start();

        Assert.True(dispatcherReady.Wait(3000));
        Assert.True(uiBlocked.Wait(3000));

        try
        {
            using var cts = new CancellationTokenSource(150);
            var sw = Stopwatch.StartNew();
            // 直接传入阻塞中的 Dispatcher：即使 Background 优先级永远排不到，取消令牌触发后也必须在短时间内退出，绝不永久挂起。
            await ThumbnailBatchLoader.LoadAllAsync(
                cards,
                c => c.Path,
                (c, img) => c.Image = img,
                maxWidth: 64,
                cts.Token,
                dispatcherOverride: stalledDispatcher);
            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 3000, $"LoadAllAsync hung on cancel: {sw.ElapsedMilliseconds}ms");
        }
        finally
        {
            releaseUi.Set();
            uiThread.Join(3000);
        }
    }

    [Fact]
    public async Task VirtualizingCenteredWrapPanelRealizesOnlyViewportSubsetFor1200Items()
    {
        await RunOnStaDispatcherAsync(() =>
        {
            var items = Enumerable.Range(0, 1200).Select(i => $"Card #{i}").ToList();
            var factory = new FrameworkElementFactory(typeof(VirtualizingCenteredWrapPanel));
            factory.SetValue(VirtualizingCenteredWrapPanel.ItemBaseWidthProperty, 252.0);
            factory.SetValue(VirtualizingCenteredWrapPanel.ItemBaseHeightProperty, 220.0);
            factory.SetValue(VirtualizingCenteredWrapPanel.ItemSpacingXProperty, 16.0);
            factory.SetValue(VirtualizingCenteredWrapPanel.ItemSpacingYProperty, 16.0);
            factory.SetValue(VirtualizingCenteredWrapPanel.ZoomScaleProperty, 0.85);

            var listBox = new ListBox
            {
                Width = 960,
                Height = 640,
                SelectionMode = SelectionMode.Extended,
                ItemsSource = items,
                ItemsPanel = new ItemsPanelTemplate(factory),
            };
            ScrollViewer.SetCanContentScroll(listBox, true);
            VirtualizingPanel.SetIsVirtualizing(listBox, true);
            VirtualizingPanel.SetVirtualizationMode(listBox, VirtualizationMode.Recycling);

            var host = new Window
            {
                Width = 980,
                Height = 680,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = false,
                Left = -20000,
                Top = -20000,
                Content = listBox,
            };

            try
            {
                host.Show();
                host.UpdateLayout();

                var panel = FindVisualChild<VirtualizingCenteredWrapPanel>(listBox);
                Assert.NotNull(panel);
                // 1200 项列表只应实例化首屏 + 缓冲行少量容器（远小于 1200）
                Assert.InRange(panel!.Children.Count, 8, 48);
                Assert.True(panel.ExtentHeight > 10_000);
                Assert.Equal(0, panel.FirstRealizedIndex);

                // 连续多次滚轮下滑 + 跳转中部 + 跳转底部 + 滚轮上滑回顶：
                // 严格验证回收复用后的容器数量与 DataContext 始终完整匹配 [FirstRealizedIndex..LastRealizedIndex]，绝不丢失或变空！
                void AssertRealizedConsistency()
                {
                    var expectedCount = panel.LastRealizedIndex - panel.FirstRealizedIndex + 1;
                    Assert.True(expectedCount >= 8, $"Unexpected tiny visible range: {panel.FirstRealizedIndex}..{panel.LastRealizedIndex}");
                    Assert.Equal(expectedCount, panel.Children.Count);
                    for (var c = 0; c < panel.Children.Count; c++)
                    {
                        var container = Assert.IsType<ListBoxItem>(panel.Children[c]);
                        var expectedItem = items[panel.FirstRealizedIndex + c];
                        Assert.Equal(expectedItem, container.DataContext);
                        Assert.True(container.RenderSize.Width > 50 && container.RenderSize.Height > 50);
                    }
                }

                AssertRealizedConsistency();

                // 模拟用户连续滚轮下滑 25 次（覆盖多轮容器回收与复用）
                for (var step = 0; step < 25; step++)
                {
                    panel.MouseWheelDown();
                    host.UpdateLayout();
                    AssertRealizedConsistency();
                }

                // 跳转中部与底部
                panel.SetVerticalOffset(5000);
                host.UpdateLayout();
                Assert.True(panel.FirstRealizedIndex > 40);
                AssertRealizedConsistency();

                panel.SetVerticalOffset(panel.ExtentHeight);
                host.UpdateLayout();
                Assert.Equal(1199, panel.LastRealizedIndex);
                AssertRealizedConsistency();

                // 连续滚轮上滑 15 次再回到顶部
                for (var step = 0; step < 15; step++)
                {
                    panel.MouseWheelUp();
                    host.UpdateLayout();
                    AssertRealizedConsistency();
                }

                panel.SetVerticalOffset(0);
                host.UpdateLayout();
                Assert.Equal(0, panel.FirstRealizedIndex);
                AssertRealizedConsistency();

                // 缩放变化后重新布局仍保持完全一致
                panel.ZoomScale = 1.2;
                host.UpdateLayout();
                AssertRealizedConsistency();
                panel.ZoomScale = 0.5;
                host.UpdateLayout();
                AssertRealizedConsistency();

                // Extended 全选（Ctrl+A 等价）在虚拟化回收模式下仍保留全部 1200 个数据项选中状态
                listBox.SelectAll();
                Assert.Equal(1200, listBox.SelectedItems.Count);

                // 滚动到中部后再触发集合 Reset（模拟筛选/排序切换）：偏移归零且新首屏卡片全部正确渲染
                panel.SetVerticalOffset(4000);
                host.UpdateLayout();
                var filtered = Enumerable.Range(0, 60).Select(i => $"Filtered #{i}").ToList();
                listBox.ItemsSource = filtered;
                host.UpdateLayout();
                Assert.Equal(0, panel.VerticalOffset);
                Assert.Equal(0, panel.FirstRealizedIndex);
                Assert.Equal(panel.LastRealizedIndex - panel.FirstRealizedIndex + 1, panel.Children.Count);
                Assert.Equal("Filtered #0", Assert.IsType<ListBoxItem>(panel.Children[0]).DataContext);
            }
            finally
            {
                host.Close();
            }

            return Task.CompletedTask;
        });
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } nested) return nested;
        }

        return null;
    }

    [Fact]
    public async Task ViewportLoaderSingleCardPrioritizePreservesOriginalRetainWindow()
    {
        // 大库（>240 张）：验证 Prioritize([selected], retainWindow: null) 不会覆写原视口保护集或误回收视口内已加载卡片。
        var dummyBitmap = CreateTinyFrozenBitmap();
        const int totalCards = 265;
        var cards = Enumerable.Range(0, totalCards).Select(i => new StubCard($"card_{i}")).ToList();
        var viewportCards = cards.Skip(240).Take(20).ToList(); // 240..259：当前可见视口卡片
        var selectedCard = cards[264]; // 未加载的新选中卡片

        await RunOnStaDispatcherAsync(async () =>
        {
            StubCard? currentSelected = null;
            using var loader = new ThumbnailViewportLoader<StubCard>(
                c => c.Path,
                c => c.Image,
                (c, img) => c.Image = img,
                () => currentSelected,
                maxWidth: 64,
                diagnosticsTag: string.Empty,
                dispatcher: Dispatcher.CurrentDispatcher,
                decodeOverride: (_, _) => (dummyBitmap, true),
                workerDegreeOverride: 2);

            // 先加载 0..239（240 张）+ 240..259（20 张视口卡片，retainWindow 明确保护 240..259）
            loader.Prioritize(cards.Take(240).ToList(), retainWindow: cards.Take(240).ToList());
            await WaitUntilAsync(() => cards.Take(240).All(c => c.Image is not null), timeoutMs: 5000);

            // 模拟滚动到 240..259：保护窗口为 viewportCards，触发软回收后保留 240 张（其中 240..259 必须全部保留）
            loader.Prioritize(viewportCards, retainWindow: viewportCards);
            await WaitUntilAsync(() => viewportCards.All(c => c.Image is not null), timeoutMs: 5000);
            Assert.All(viewportCards, c => Assert.NotNull(c.Image));

            // 关键断言：用户点击选中无图卡片，触发 Prioritize([selectedCard], retainWindow: null)
            currentSelected = selectedCard;
            loader.Prioritize([selectedCard], retainWindow: null);
            // 同步阶段绝不误回收视口卡片
            Assert.All(viewportCards, c => Assert.NotNull(c.Image));

            // 即使 selectedCard 解码回填并触发 FlushAsync -> EvictDistantOnUiThread（总数再次超过 240），
            // 原视口 retainWindow 内的全部 20 张卡片仍必须完好保留，绝不白屏闪烁！
            await WaitUntilAsync(() => selectedCard.Image is not null, timeoutMs: 5000);
            Assert.NotNull(selectedCard.Image);
            Assert.All(viewportCards, c => Assert.NotNull(c.Image));
        });
    }

    [Fact]
    public async Task ViewportLoaderPromotesAlreadyQueuedCardToHead()
    {
        // 已在队尾排队的卡片再次被 Prioritize 时，必须移动到队首优先于其余排队卡片被解码。
        var dummyBitmap = CreateTinyFrozenBitmap();
        var cards = Enumerable.Range(0, 8).Select(i => new StubCard($"promo_{i}")).ToList();
        using var firstEntered = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        var decodeOrder = new ConcurrentQueue<string>();

        await RunOnStaDispatcherAsync(async () =>
        {
            using var loader = new ThumbnailViewportLoader<StubCard>(
                c => c.Path,
                c => c.Image,
                (c, img) => c.Image = img,
                () => null,
                maxWidth: 64,
                diagnosticsTag: string.Empty,
                dispatcher: Dispatcher.CurrentDispatcher,
                decodeOverride: (path, ct) =>
                {
                    decodeOrder.Enqueue(path);
                    if (path == "promo_0")
                    {
                        firstEntered.Set();
                        releaseFirst.Wait(TimeSpan.FromSeconds(5));
                    }
                    return (dummyBitmap, true);
                },
                workerDegreeOverride: 1);

            // 单工作线程：promo_0 立刻开始解码并暂停；promo_1..promo_7 按顺序留在 _queue 中，promo_7 位于队尾。
            loader.Prioritize(cards, retainWindow: cards);
            Assert.True(firstEntered.Wait(3000), "First decode worker did not start in time");

            // 将已在队尾等待的 promo_7 再次 Prioritize，应被提升至队首（且不重复解码）。
            loader.Prioritize([cards[7]], retainWindow: null);
            releaseFirst.Set();

            await WaitUntilAsync(() => cards.All(c => c.Image is not null), timeoutMs: 5000);

            var order = decodeOrder.ToArray();
            Assert.Equal(cards.Count, order.Length);
            Assert.Equal("promo_0", order[0]);
            Assert.Equal("promo_7", order[1]);
        });
    }

    [Fact]
    public void StartupDiagnosticsWatchdogDelayedUiCallbackDoesNotThrowAfterTimeoutOrStop()
    {
        // 验证看门狗超时并停止后，滞后在 UI 线程执行的 BeginInvoke 回调绝不抛出 ObjectDisposedException。
        var logPath = Path.Combine(_root, "watchdog-race", "startup.log");
        using var dispatcherReady = new ManualResetEventSlim(false);
        using var uiBlocked = new ManualResetEventSlim(false);
        using var releaseUi = new ManualResetEventSlim(false);
        Dispatcher? uiDispatcher = null;
        Exception? capturedUiException = null;

        var uiThread = new Thread(() =>
        {
            uiDispatcher = Dispatcher.CurrentDispatcher;
            uiDispatcher.UnhandledException += (_, e) =>
            {
                capturedUiException = e.Exception;
                e.Handled = true;
            };
            dispatcherReady.Set();

            // 主动阻塞 UI 线程，使看门狗发出的 Send 优先级回调积压在消息队列中，直到看门狗超时并退出后才执行。
            uiDispatcher.BeginInvoke(() =>
            {
                uiBlocked.Set();
                releaseUi.Wait(TimeSpan.FromSeconds(5));
            });

            Dispatcher.Run();
        });
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.IsBackground = true;
        uiThread.Start();

        Assert.True(dispatcherReady.Wait(3000));
        Assert.True(uiBlocked.Wait(3000));

        try
        {
            StartupDiagnostics.StartUiStallWatchdog(
                uiDispatcher!,
                activeDuration: TimeSpan.FromMilliseconds(160),
                stallThreshold: TimeSpan.FromMilliseconds(60),
                pollInterval: TimeSpan.FromMilliseconds(40),
                logPath: logPath);

            // 等待看门狗记录 [UI-STALL] 并完成监测窗口退出，再显式 StopWatchdog()
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2000 && (!File.Exists(logPath) || !File.ReadAllText(logPath).Contains("[UI-STALL]")))
                Thread.Sleep(25);

            Thread.Sleep(200);
            StartupDiagnostics.StopWatchdog();

            // 放行 UI 线程，让滞后排队的看门狗回调真正执行，并排空消息队列后退出
            releaseUi.Set();
            uiDispatcher!.Invoke(() => { }, DispatcherPriority.Background);
            uiDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            Assert.True(uiThread.Join(3000));

            Assert.Null(capturedUiException);
            Assert.True(File.Exists(logPath));
            Assert.Contains("[UI-STALL]", File.ReadAllText(logPath));
        }
        finally
        {
            StartupDiagnostics.StopWatchdog();
            releaseUi.Set();
            if (uiThread.IsAlive)
            {
                try { uiDispatcher?.BeginInvokeShutdown(DispatcherPriority.Send); } catch { }
                uiThread.Join(2000);
            }
        }
    }

    [Fact]
    public async Task ViewportLoaderRapidPrioritizeAndDisposeProducesNoUnobservedExceptions()
    {
        var unobserved = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            lock (unobserved) unobserved.Add(e.Exception);
            e.SetObserved();
        };
        TaskScheduler.UnobservedTaskException += handler;

        try
        {
            await RunOnStaDispatcherAsync(async () =>
            {
                var bitmap = CreateTinyFrozenBitmap();
                for (var round = 0; round < 50; round++)
                {
                    var cards = Enumerable.Range(0, 12).Select(i => new StubCard($"card_{round}_{i}.png")).ToList();
                    var loader = new ThumbnailViewportLoader<StubCard>(
                        c => c.Path,
                        c => c.Image,
                        (c, img) => c.Image = img,
                        () => null,
                        maxWidth: 64,
                        diagnosticsTag: "RaceTest",
                        dispatcher: Dispatcher.CurrentDispatcher,
                        decodeOverride: (_, ct) =>
                        {
                            ct.ThrowIfCancellationRequested();
                            return (bitmap, true);
                        },
                        workerDegreeOverride: 2);

                    // 并发发起 Prioritize 与 Dispose，验证无 ObjectDisposedException 泄漏为未观察异常。
                    var disposeTask = Task.Run(() => loader.Dispose());
                    loader.Prioritize(cards, cards);
                    await disposeTask;
                    loader.Dispose();
                }
            });

            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }

        Assert.Empty(unobserved);
    }

    private static BitmapSource CreateTinyFrozenBitmap()
    {
        var bmp = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[4], 4);
        bmp.Freeze();
        return bmp;
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (!predicate())
        {
            if (sw.ElapsedMilliseconds >= timeoutMs)
                throw new TimeoutException($"Condition not met within {timeoutMs}ms.");
            await Task.Delay(15);
        }
    }

    private sealed class StubCard(string path)
    {
        public string Path { get; } = path;
        public BitmapSource? Image { get; set; }
    }

    private void TrackCacheKey(string sourcePath, int maxWidth)
    {
        var key = ThumbnailCache.Key(sourcePath, maxWidth);
        _cacheFilesToClean.Add(Path.Combine(ThumbnailCache.Root, key + ".png"));
    }

    private static void WriteSolidImage(string path, int width, int height, SKEncodedImageFormat format, SKColor? color = null)
    {
        using var bmp = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(color ?? new SKColor(30, 140, 220));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(format, 85);
        File.WriteAllBytes(path, data.ToArray());
    }

    /// <summary>将合法 1x1 PNG 的 IHDR 宽高改写为指定超大尺寸并重算 CRC32，构造不足百字节的超高分辨率测试样本。</summary>
    private static byte[] BuildPatchedDimensionPng(int width, int height)
    {
        using var bmp = new SKBitmap(new SKImageInfo(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var png = data.ToArray();

        // PNG 布局：8 字节签名 + 4 字节 IHDR 长度(13) + 4 字节 "IHDR" + 13 字节 IHDR payload + 4 字节 CRC
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20, 4), (uint)height);
        var crc = ComputeCrc32(png.AsSpan(12, 17)); // "IHDR" (4) + payload (13)
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29, 4), crc);
        return png;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> span)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var b in span)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return ~crc;
    }

    private static Task RunOnStaDispatcherAsync(Func<Task> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var frame = new DispatcherFrame();

            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    frame.Continue = false;
                }
            });

            Dispatcher.PushFrame(frame);
            dispatcher.InvokeShutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return tcs.Task;
    }

    public void Dispose()
    {
        foreach (var cacheFile in _cacheFilesToClean)
        {
            try { if (File.Exists(cacheFile)) File.Delete(cacheFile); } catch { }
        }

        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
