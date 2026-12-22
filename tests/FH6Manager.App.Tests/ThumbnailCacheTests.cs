using System.Reflection;
using FH6Manager.App.Services;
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
}
