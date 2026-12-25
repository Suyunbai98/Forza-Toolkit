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
    public void ShortRowWithMissingNameColumnDoesNotThrow()
    {
        var rows = new StringBuilder();
        for (var i = 1; i <= 600; i++)
        {
            if (i > 1) rows.Append(',');
            rows.Append($"[{i},2020,\"Car {i}\",\"车{i}\"]");
        }
        rows.Append(",[9999,2020,\"\"]"); // name_en 为空，且缺少 name 列；旧代码会越界

        var json = "{\"cols\":[\"id\",\"year\",\"name_en\",\"name\"],\"rows\":[" + rows + "]}";
        Assert.True(CarTableUpdater.TryBuildTable(json, out var table, out var error), error);
        Assert.Equal(600, table.Count);
        Assert.False(table.ContainsKey(9999));
    }

    [Fact]
    public async Task WriteAtomicReplacesExistingFileAndLeavesNoTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fh6ct_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "cars-gitee.json");
            await CarTableUpdater.WriteAtomicAsync(path, "{\"a\":1}");
            await CarTableUpdater.WriteAtomicAsync(path, "{\"a\":2}");

            Assert.Equal("{\"a\":2}", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp-*"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RejectsTooFewRows()
    {
        var json = BuildDataJson(10);
        Assert.False(CarTableUpdater.TryBuildTable(json, out _, out _));
    }

    [Fact]
    public void WritesToSoftwareDataDirectoryWithoutTouchingLocalAppData()
    {
        var root = Path.Combine(Path.GetTempPath(), "fh6portable_" + Guid.NewGuid().ToString("N"));
        var appDir = Path.Combine(root, "程序");
        var dataDir = Path.Combine(root, "数据");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(dataDir);

        try
        {
            // 发行包布局：程序/ 同级存在 数据/ 时，写入定位直接命中同级 数据/
            var resolved = CarCatalog.ResolveWritableDataDirectory(appDir);
            Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir)), resolved);
            Assert.NotEqual(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(CarCatalog.UserDataDirectory)),
                resolved,
                StringComparer.OrdinalIgnoreCase);

            // 只读查找绝不创建目录，也不包含 %LocalAppData%
            var emptyDir = Path.Combine(root, "empty");
            Directory.CreateDirectory(emptyDir);
            var existing = CarCatalog.TryResolveExistingDataDirectories(emptyDir);
            Assert.False(Directory.Exists(Path.Combine(emptyDir, "数据")));
            Assert.DoesNotContain(existing,
                d => string.Equals(d, CarCatalog.UserDataDirectory, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
