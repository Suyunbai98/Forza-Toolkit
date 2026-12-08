using FH6Manager.App.Hud;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class HudRenderLoopTests
{
    [Fact]
    public void IntervalUpdatesWithoutStarting()
    {
        var loop = new HudRenderLoop();

        Assert.False(loop.IsAttached);
        loop.UpdateInterval(33);
        Assert.Equal(33, loop.FrameIntervalMs);
        loop.UpdateInterval(0);
        Assert.Equal(1, loop.FrameIntervalMs);
        loop.Stop();
    }
}
