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
}
