using FH6Manager.App.Hud;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class HudPlacementTests
{
    [Fact]
    public void SecondaryMonitorPositionsAreNotPulledBackToPrimary()
    {
        // 主屏 0..1920，副屏在左侧 -1920..0
        const double origin = -1920;
        const double extent = 3840;

        // 位于副屏的窗口应保持不变
        Assert.Equal(-1500, HudPlacement.ClampAxis(-1500, 500, origin, extent));
        Assert.Equal(-500, HudPlacement.ClampAxis(-500, 500, origin, extent));

        // 完全越界才夹到虚拟桌面边界
        Assert.Equal(-1920, HudPlacement.ClampAxis(-3000, 500, origin, extent));
        Assert.Equal(1420, HudPlacement.ClampAxis(5000, 500, origin, extent));
    }

    [Fact]
    public void SingleMonitorClampMatchesOldBehaviour()
    {
        Assert.Equal(0, HudPlacement.ClampAxis(-100, 500, 0, 1920));
        Assert.Equal(1420, HudPlacement.ClampAxis(3000, 500, 0, 1920));
    }
}
