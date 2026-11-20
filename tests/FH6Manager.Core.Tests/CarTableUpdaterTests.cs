using System.Text;
using FH6Manager.Core.Cars;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class CarTableUpdaterTests
{
    private static string BuildDataJson(int count)
    {
        var rows = new StringBuilder();
        for (var i = 1; i <= count; i++)
        {
            if (i > 1) rows.Append(',');
            rows.Append($"[{i},2020,\"车{i}\",\"Car {i}\"]");
        }

        return "{\"cols\":[\"id\",\"year\",\"name\",\"name_en\"],\"rows\":[" + rows + "]}";
    }

    [Fact]
    public void ExtractsEmbeddedDataObject()
    {
        var html = "<script>const DATA = " + BuildDataJson(3) + ";</script>";
        Assert.True(CarTableUpdater.TryExtractDataJson(html, out var json, out var error), error);
        Assert.StartsWith("{\"cols\"", json);
    }

    [Fact]
    public void BuildsYearFirstNameTable()
    {
        var html = "<script>const DATA = " + BuildDataJson(600) + ";</script>";
        Assert.True(CarTableUpdater.TryExtractDataJson(html, out var json, out _));
        Assert.True(CarTableUpdater.TryBuildTable(json, out var table, out var error), error);
        Assert.Equal(600, table.Count);
        Assert.Equal("2020 Car 1", table[1]);
    }

    [Fact]
    public void RejectsTooFewRows()
    {
        var json = BuildDataJson(10);
        Assert.False(CarTableUpdater.TryBuildTable(json, out _, out _));
    }
}
