using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class InGameLiveryLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6layout_" + Guid.NewGuid().ToString("N"));

    private static LiveryItem Item(string name, int containerCarId) => new()
    {
        ContainerName = name,
        DirectoryPath = Path.Combine(Path.GetTempPath(), name),
        ContainerCarId = containerCarId,
        CarId = containerCarId,
    };

    private static readonly LiveryItem[] Sample =
    [
        Item("Livery_0100_20260101000001", 100),
        Item("Livery_0100_20260101000002", 100),
        Item("Livery_0050_20260101000003", 50),
        Item("Livery_0200_20260101000004", 200),
        Item("Livery_0050_20260101000005", 50),
    ];

    [Fact]
    public void SortsByCarThenContainerNameAndComputesTwoRowGrid()
    {
        var layout = InGameLiveryLayout.Build(Sample);

        Assert.Equal(2, layout.Rows);
        Assert.Equal(5, layout.LocalCount);
        Assert.Equal(3, layout.TotalColumns); // ceil(5/2)

        Assert.True(layout.TryGetSlot("Livery_0050_20260101000003", out var a));
        Assert.True(layout.TryGetSlot("Livery_0050_20260101000005", out var b));
        Assert.True(layout.TryGetSlot("Livery_0100_20260101000001", out var c));
        Assert.True(layout.TryGetSlot("Livery_0100_20260101000002", out var d));
        Assert.True(layout.TryGetSlot("Livery_0200_20260101000004", out var e));

        Assert.Equal((0, 1, 1), (a.Index, a.Row, a.Column));
        Assert.Equal((1, 2, 1), (b.Index, b.Row, b.Column));
        Assert.Equal((2, 1, 2), (c.Index, c.Row, c.Column));
        Assert.Equal((3, 2, 2), (d.Index, d.Row, d.Column));
        Assert.Equal((4, 1, 3), (e.Index, e.Row, e.Column));
        Assert.Equal("1行3列", e.PositionLabel);
    }

    [Theory]
    [InlineData(2, 1, 2)]
    [InlineData(3, 3, 1)]
    public void ServerOffsetShiftsFirstLocalItem(int rows, int expectedRow, int expectedColumn)
    {
        var layout = InGameLiveryLayout.Build(Sample, rows, serverOffset: 2);

        Assert.True(layout.TryGetSlot("Livery_0050_20260101000003", out var first));
        Assert.Equal(expectedRow, first.Row);
        Assert.Equal(expectedColumn, first.Column);
        Assert.Equal(0, first.Index);
        Assert.Equal((5 + 2 + rows - 1) / rows, layout.TotalColumns);
    }

    [Fact]
    public void OddCountUsesCeilingColumns()
    {
        var layout = InGameLiveryLayout.Build(Sample.Take(3));
        Assert.Equal(2, layout.TotalColumns);
        var threeRow = InGameLiveryLayout.Build(Sample.Take(4), rows: 3);
        Assert.Equal(2, threeRow.TotalColumns);
    }

    [Fact]
    public void PathFromOriginUsesWrapWhenShorter()
    {
        var layout = InGameLiveryLayout.Build(Sample);
        Assert.True(layout.TryGetSlot("Livery_0050_20260101000003", out var origin));

        var zero = InGameLiveryLayout.PlanFromOrigin(origin);
        Assert.Empty(zero.Steps);
        Assert.Equal(0, zero.TotalPresses);
        Assert.Contains("无需按键", zero.FormatPath());

        Assert.True(layout.TryGetSlot("Livery_0100_20260101000001", out var rightSlot)); // 1行2列
        var right = InGameLiveryLayout.PlanFromOrigin(rightSlot);
        var rightStep = Assert.Single(right.Steps);
        Assert.Equal(NavDirection.Right, rightStep.Direction);
        Assert.Equal(1, rightStep.Count);
        Assert.False(rightStep.StartsWithWrap);

        Assert.True(layout.TryGetSlot("Livery_0200_20260101000004", out var farRight)); // 1行3列, totalCols 3
        var wrap = InGameLiveryLayout.PlanFromOrigin(farRight);
        var wrapStep = Assert.Single(wrap.Steps);
        Assert.Equal(NavDirection.Left, wrapStep.Direction);
        Assert.Equal(1, wrapStep.Count);
        Assert.True(wrapStep.StartsWithWrap);
        Assert.Equal("←×1", wrap.FormatPath());

        Assert.True(layout.TryGetSlot("Livery_0050_20260101000005", out var row2)); // 2行1列
        var down = InGameLiveryLayout.PlanFromOrigin(row2);
        var downStep = Assert.Single(down.Steps);
        Assert.Equal(NavDirection.Down, downStep.Direction);
        Assert.Equal(1, downStep.Count);
        Assert.Equal("↓×1", down.FormatPath());
    }

    [Fact]
    public void PathIsAlwaysHorizontalThenVertical()
    {
        var layout = InGameLiveryLayout.Build(Sample);
        Assert.True(layout.TryGetSlot("Livery_0200_20260101000004", out var slot)); // 1行3列
        var slotWithDown = slot with { Row = 2 };
        var plan = InGameLiveryLayout.PlanFromOrigin(slotWithDown);

        Assert.Equal(2, plan.Steps.Count);
        Assert.Equal(NavDirection.Left, plan.Steps[0].Direction);
        Assert.True(plan.Steps[0].StartsWithWrap);
        Assert.Equal(NavDirection.Down, plan.Steps[1].Direction);
        Assert.Equal("←×1 ↓×1", plan.FormatPath());
        Assert.Equal(2, plan.TotalPresses);
    }

    [Fact]
    public void ClampsRowsAndOffsetAndScanQuickIgnoresNonLivery()
    {
        var layout = InGameLiveryLayout.Build(Sample, rows: 9, serverOffset: 999);
        Assert.Equal(3, layout.Rows);
        Assert.Equal(50, layout.ServerLiveriesOffset);

        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "Livery_0100_20260101000001"));
        Directory.CreateDirectory(Path.Combine(_root, "Livery_0050_20260101000002"));
        Directory.CreateDirectory(Path.Combine(_root, "BaseLivery_0001"));
        Directory.CreateDirectory(Path.Combine(_root, "SoulBoundLivery_0100_20260101000003"));
        Directory.CreateDirectory(Path.Combine(_root, "junk"));

        var scanned = InGameLiveryLayout.ScanQuick(_root);
        Assert.Equal(2, scanned.LocalCount);
        Assert.True(scanned.TryGetSlot("Livery_0050_20260101000002", out var first));
        Assert.Equal(1, first.Row);
        Assert.Equal(1, first.Column);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
