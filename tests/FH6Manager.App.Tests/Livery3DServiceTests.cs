using FH6Manager.App.Services;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class Livery3DServiceTests
{
    private sealed class TrackedResource : IDisposable
    {
        public int DisposeCount;
        public void Dispose() => Interlocked.Increment(ref DisposeCount);
    }

    [Fact]
    public void RefCountedResourceDefersDisposeUntilLastLeaseReleases()
    {
        var tracked = new TrackedResource();
        var holder = new RefCountedResource<TrackedResource>(tracked);

        var lease1 = holder.TryAcquire();
        var lease2 = holder.TryAcquire();
        Assert.NotNull(lease1);
        Assert.NotNull(lease2);
        Assert.Same(tracked, lease1!.Value);

        // 模拟关窗延迟回收或切换目录时后台仍在烘焙：不得提前 Dispose，且拒绝新租借。
        holder.RequestDispose();
        Assert.Equal(0, tracked.DisposeCount);
        Assert.Null(holder.TryAcquire());

        lease1.Dispose();
        Assert.Equal(0, tracked.DisposeCount);

        // 重复释放同一租借幂等安全。
        lease1.Dispose();
        Assert.Equal(0, tracked.DisposeCount);

        // 最后一个租借退出后立即释放且仅释放一次。
        lease2!.Dispose();
        Assert.Equal(1, tracked.DisposeCount);
    }

    [Fact]
    public void WriteLiveTexturesUsesUniqueGenerationsAndPrunesStaleSessionFiles()
    {
        var service = new Livery3DService();
        var stale = System.IO.Path.Combine(service.LiveCacheDir, "body_oldsession_999.png");
        System.IO.Directory.CreateDirectory(service.LiveCacheDir);
        System.IO.File.WriteAllBytes(stale, [1, 2, 3]);

        try
        {
            var g1 = service.NextRenderGeneration();
            var g2 = service.NextRenderGeneration();
            Assert.True(g2 > g1);

            var (b1, _) = service.WriteLiveTextures(g1, [0x89, 0x50], []);
            var (b2, _) = service.WriteLiveTextures(g2, [0x89, 0x51], []);
            Assert.NotNull(b1);
            Assert.NotNull(b2);
            Assert.NotEqual(b1, b2);
            Assert.False(System.IO.File.Exists(stale));
        }
        finally
        {
            service.DisposeNow();
        }
    }

    [Fact]
    public void InvalidateCarCatalogReloadsFreshInstance()
    {
        var service = new Livery3DService();
        try
        {
            var first = service.GetCarCatalog();
            var cached = service.GetCarCatalog();
            Assert.Same(first, cached);

            service.InvalidateCarCatalog();
            var refreshed = service.GetCarCatalog();
            Assert.NotSame(first, refreshed);
        }
        finally
        {
            service.DisposeNow();
        }
    }
}
