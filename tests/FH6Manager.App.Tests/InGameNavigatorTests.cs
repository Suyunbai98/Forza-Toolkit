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
}
