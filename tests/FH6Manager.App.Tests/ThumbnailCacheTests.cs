using System.IO;
using System.Reflection;
using FH6Manager.App.Services;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

[Collection("ThumbnailCache")]
public sealed class ThumbnailCacheTests
{
    [Fact]
    public void ConcurrentFirstUsePublishesEnabledState()
    {
        var type = typeof(ThumbnailCache);
        var init = type.GetField("_initialized", BindingFlags.NonPublic | BindingFlags.Static)!;
        var enabled = type.GetField("_enabled", BindingFlags.NonPublic | BindingFlags.Static)!;
        init.SetValue(null, false);
        enabled.SetValue(null, false);

        var results = new bool[64];
        Parallel.For(0, results.Length, i => results[i] = ThumbnailCache.Enabled);

        // 所有并发线程都必须看到完整初始化后的 _enabled，而不能出现 false。
        Assert.All(results, Assert.True);
        Assert.True(ThumbnailCache.Enabled);
    }

    [Fact]
    public void LoaderUsesMetadataHotCacheAndRebuildsCorruptCache()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fh6thumb_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var source = Path.Combine(dir, "livery.png");
        var key = "";
        var cachePath = "";

        try
        {
            using (var bmp = new SKBitmap(new SKImageInfo(120, 80, SKColorType.Bgra8888, SKAlphaType.Premul)))
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(new SKColor(200, 60, 30));
                using var image = SKImage.FromBitmap(bmp);
                using var data = image.Encode(SKEncodedImageFormat.Png, 90);
                File.WriteAllBytes(source, data.ToArray());
            }

            key = ThumbnailCache.Key(source, 64);
            cachePath = Path.Combine(ThumbnailCache.Root, key + ".png");

            var first = ThumbnailLoader.Load(source, 64);
            Assert.NotNull(first);
            Assert.Equal(64, first!.PixelWidth);
            Assert.Equal(43, first.PixelHeight);
            Assert.True(ThumbnailCacheWriter.WaitUntilIdle(5000));
            Assert.True(File.Exists(cachePath));

            // 热缓存：只读 stat 键 + Skia 解码 PNG（无文件句柄锁）。
            var hot = ThumbnailLoader.Load(source, 64);
            Assert.NotNull(hot);
            Assert.Equal(64, hot!.PixelWidth);

            // 损坏缓存：立即覆盖写文件不得因文件锁失败；再次加载自动冷解码并异步覆盖重建。
            File.WriteAllText(cachePath, "not a png");
            var repaired = ThumbnailLoader.Load(source, 64);
            Assert.NotNull(repaired);
            Assert.Equal(64, repaired!.PixelWidth);
            Assert.True(ThumbnailCacheWriter.WaitUntilIdle(5000));
            Assert.True(new FileInfo(cachePath).Length > 20);

            // 同一次运行内再次访问重建后的同一缓存路径：立即读到新文件。
            var hotAfterRepair = ThumbnailLoader.Load(source, 64);
            Assert.NotNull(hotAfterRepair);
            Assert.Equal(64, hotAfterRepair!.PixelWidth);

            // 源文件修改（长度/修改时间变化）→ 键变化，缓存自动失效。
            File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddSeconds(10));
            Assert.NotEqual(key, ThumbnailCache.Key(source, 64));
            var changed = ThumbnailLoader.Load(source, 64);
            Assert.NotNull(changed);
            Assert.Equal(64, changed!.PixelWidth);
        }
        finally
        {
            try { if (cachePath.Length > 0 && File.Exists(cachePath)) File.Delete(cachePath); } catch { }
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void CheckCacheCapacityPrunesOldestFilesBelowTargetLimit()
    {
        Assert.True(ThumbnailCache.Enabled);
        var created = new List<string>();
        var baseTime = DateTime.UtcNow.AddHours(-2);

        try
        {
            for (var i = 0; i < 6; i++)
            {
                var path = Path.Combine(ThumbnailCache.Root, $"prune_test_{Guid.NewGuid():N}_{i}.png");
                File.WriteAllBytes(path, new byte[8 * 1024]);
                File.SetLastWriteTimeUtc(path, baseTime.AddMinutes(i));
                created.Add(path);
            }

            // 触发按容量裁剪：总计 >= 48KB，强制裁剪到 <= 20KB
            ThumbnailCache.CheckCacheCapacity(force: true, maxBytes: 32 * 1024, pruneToBytes: 20 * 1024);

            var remainingBytes = Directory.GetFiles(ThumbnailCache.Root, "*.png").Sum(f => new FileInfo(f).Length);
            Assert.True(remainingBytes <= 20 * 1024, $"Expected <= 20KB after prune, got {remainingBytes}");
        }
        finally
        {
            foreach (var p in created)
                try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    [Fact]
    public async Task ClearAsyncInvalidatesConcurrentWritesLeavingZeroPngs()
    {
        ThumbnailCacheWriter.ResetForTests();
        Assert.True(ThumbnailCache.Enabled);
        await ThumbnailCacheWriter.ClearAsync();

        var pixels = new byte[16 * 16 * 4];
        for (var i = 0; i < 40; i++)
            ThumbnailCacheWriter.TryEnqueue($"clear_race_{i}_{Guid.NewGuid():N}", 16, 16, 16 * 4, pixels);

        await ThumbnailCacheWriter.ClearAsync();
        Assert.True(ThumbnailCacheWriter.WaitUntilIdle(5000));

        var remaining = Directory.GetFiles(ThumbnailCache.Root, "*.png");
        Assert.Empty(remaining);
    }
}