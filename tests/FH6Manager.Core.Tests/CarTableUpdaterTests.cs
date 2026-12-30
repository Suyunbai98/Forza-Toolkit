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

    [Fact]
    public void BuildsWheelSpecJsonFromEmbeddedDataAndLoadsCatalog()
    {
        var fullCols = new[]
        {
            "Id", "MediaName",
            "FrontTireWidthMM", "FrontTireAspect", "FrontWheelDiameterIN",
            "RearTireWidthMM", "RearTireAspect", "RearWheelDiameterIN",
            "FrontStockRideHeight", "RearStockRideHeight", "IsOpenWheel"
        };
        var fullJson = "[" + string.Join(",", fullCols.Select(n => $"{{\"n\":\"{n}\"}}")) + "]";
        var rows = new StringBuilder();
        for (var i = 1; i <= 600; i++)
        {
            if (i > 1) rows.Append(',');
            if (i == 1)
                rows.Append($"[{i},\"TEST_CAR_{i}\",225,50,16,305,30,20,0.175,0.160,0]");
            else
                rows.Append($"[{i},\"TEST_CAR_{i}\",245,40,18,245,40,18,0.150,0.150,0]");
        }

        var dataJson =
            "{\"full\":" + fullJson +
            ",\"fullRows\":[" + rows + "]" +
            ",\"tireW\":{\"1\":{\"sf\":275,\"sr\":335}}" +
            ",\"wideFull\":{\"1\":{\"s\":[1.76,4.29,1.23,2.42,1.69,1.69,0.175,0.175,275,335],\"k\":[[1,20000,0,1.93,4.83,1.23,2.42,1.92,1.93,0.175,0.175,345,355]]}}}";

        Assert.True(CarTableUpdater.TryBuildWheelSpecJson(dataJson, out var wheelJson, out var count, out var error), error);
        Assert.Equal(600, count);

        var tempFile = Path.Combine(Path.GetTempPath(), "fh6wheels_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(tempFile, wheelJson);
            var catalog = CarWheelSpecCatalog.Load(tempFile);
            Assert.Equal(600, catalog.Count);
            Assert.True(catalog.TryGetById(1, out var spec));
            Assert.Equal("TEST_CAR_1", spec.MediaName);
            Assert.Equal(225, spec.FrontTireWidthMm);
            Assert.Equal(305, spec.RearTireWidthMm);
            Assert.Equal(275, spec.StockMaxFrontWidthMm);
            Assert.Equal(335, spec.StockMaxRearWidthMm);
            Assert.Single(spec.Kits);
            Assert.InRange(spec.Kits[0].FrontTrackOuter, 1.919f, 1.921f);
            Assert.InRange(spec.Kits[0].RearTrackOuter, 1.929f, 1.931f);
            Assert.Equal(345, spec.Kits[0].MaxFrontWidthMm);
            Assert.Equal(355, spec.Kits[0].MaxRearWidthMm);
        }
        finally
        {
            try { File.Delete(tempFile); } catch { }
        }
    }

    [Fact]
    public void DefaultWheelSpecCatalogLoadsAll705Fh6Cars()
    {
        var catalog = CarWheelSpecCatalog.LoadDefault();
        Assert.True(catalog.Count >= 700, $"Expected >= 700 wheel specs, got {catalog.Count}");

        Assert.True(catalog.TryGetById(4175, out var f450Fe));
        Assert.Equal("FOR_F450DRWFE_20", f450Fe.MediaName);
        Assert.Equal(370, f450Fe.FrontTireWidthMm);
        Assert.Equal(535, f450Fe.RearTireWidthMm);
        Assert.InRange(f450Fe.FrontStockRideHeight, 0.896f, 0.898f);

        Assert.True(catalog.TryGetById(4164, out var brzFe));
        Assert.Equal("SUB_BRZFE_22", brzFe.MediaName);
        Assert.Equal(365, brzFe.FrontTireWidthMm);
        Assert.Equal(365, brzFe.RearTireWidthMm);
        Assert.True(brzFe.IsOpenWheel);

        Assert.True(catalog.TryGetById(3227, out var pista));
        Assert.Equal(245, pista.FrontTireWidthMm);
        Assert.Equal(305, pista.RearTireWidthMm);

        Assert.True(catalog.TryGetById(3606, out var essenza));
        Assert.Equal(285, essenza.FrontTireWidthMm);
        Assert.Equal(355, essenza.RearTireWidthMm);

        Assert.True(catalog.TryGetById(4144, out var rx7));
        Assert.Equal(225, rx7.FrontTireWidthMm);
        Assert.Equal(225, rx7.RearTireWidthMm);
        Assert.Equal(3, rx7.Kits.Count);
    }
}
