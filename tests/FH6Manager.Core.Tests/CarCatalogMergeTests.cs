using FH6Manager.Core.Cars;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class CarCatalogMergeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6cars_" + Guid.NewGuid().ToString("N"));

    public CarCatalogMergeTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void MergesBothSchemasAndKeepsModel()
    {
        var local = Path.Combine(_root, "car_ids.json");
        File.WriteAllText(local, """
        {
          "247": { "model": "TOY_2000GT_69", "name": "Toyota 2000GT 69", "version": "FH5, FH6" }
        }
        """);

        var gitee = Path.Combine(_root, "cars-gitee.json");
        File.WriteAllText(gitee, """
        {
          "_updated": "2026-11-05T00:48:47+08:00",
          "fh6": {
            "247": "1969 Toyota 2000GT",
            "4282": "2024 Ferrari F80"
          }
        }
        """);

        var catalog = CarCatalog.LoadMerged([local, gitee]);

        Assert.Equal(2, catalog.Count);
        Assert.True(catalog.TryGet(247, out var existing));
        Assert.Equal("Toyota 2000GT 69", existing.Name);
        Assert.Equal("TOY_2000GT_69", existing.Model);

        Assert.True(catalog.TryGet(4282, out var added));
        Assert.Equal("2024 Ferrari F80", added.Name);
        Assert.Equal(string.Empty, added.Model);
    }

    [Fact]
    public void IgnoresBrokenFiles()
    {
        var broken = Path.Combine(_root, "broken.json");
        File.WriteAllText(broken, "not json");

        var catalog = CarCatalog.LoadMerged([broken]);
        Assert.Equal(0, catalog.Count);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
