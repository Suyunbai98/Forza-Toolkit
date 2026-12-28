using System.IO;
using System.Reflection;
using FH6Manager.App.Services;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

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
}