using System.IO;
using FH6Manager.App.Services;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class InGameNavigatorTests
{
    [Fact]
    public async Task MissingContainerReturnsLiveryNotInSaveBeforeTouchingWindows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fh6nav_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var outcome = await InGameNavigator.NavigateAsync(dir, "Livery_0001_20260101000000",
                new InGameNavigationTiming(2, 0, 50, 10, 15, 0, 0, false));
            Assert.Equal(NavigationOutcome.LiveryNotInSave, outcome);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SettingsSnapshotClampsTimingToSafeRanges()
    {
        var s = new InGameNavigationSettings
        {
            MyDesignsRows = 9, ServerLiveriesOffset = 999,
            NavSwitchDelayMs = 1, NavKeyHoldMs = 1, NavKeyIntervalMs = 1,
            NavWrapDelayMs = -5, NavTurnDelayMs = 99999,
        };

        var t = s.Snapshot();
        Assert.Equal((3, 50, 50, 10, 15, 0, 2000), (t.Rows, t.ServerLiveriesOffset, t.SwitchDelayMs, t.KeyHoldMs, t.KeyIntervalMs, t.WrapDelayMs, t.TurnDelayMs));
    }

    [Fact]
    public void CursorProtectionIsFailClosedWhenParkOrQueryFails()
    {
        // 开启 ParkCursor 时，停靠失败必须立即返回 false（中止定位、不发任何方向键）。
        Assert.False(InGameNavigator.TryEnsureCursorParked(
            parkCursor: true,
            () => (false, default),
            out var guardOnFail,
            out _));
        Assert.False(guardOnFail);

        // 停靠成功时开启鼠标保护并记录停靠点。
        Assert.True(InGameNavigator.TryEnsureCursorParked(
            parkCursor: true,
            () => (true, new InGameNavigator.Native.POINT { X = 100, Y = 200 }),
            out var guardOnSuccess,
            out var parked));
        Assert.True(guardOnSuccess);
        Assert.Equal(100, parked.X);
        Assert.Equal(200, parked.Y);

        // GetCursorPos 失败时 IsCursorAt 必须返回 false（Fail-Closed，不得误判为安全）。
        Assert.False(InGameNavigator.IsCursorAt(parked, () => (false, default)));
        // 在容差内返回 true，超出容差返回 false。
        Assert.True(InGameNavigator.IsCursorAt(parked, () => (true, new InGameNavigator.Native.POINT { X = 105, Y = 205 })));
        Assert.False(InGameNavigator.IsCursorAt(parked, () => (true, new InGameNavigator.Native.POINT { X = 140, Y = 200 })));
    }
}
