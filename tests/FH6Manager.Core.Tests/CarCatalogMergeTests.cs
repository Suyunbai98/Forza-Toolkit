using FH6Manager.Core.Cars;
using FH6Manager.Core.Save;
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
        Assert.Equal("1969 Toyota 2000GT", existing.Name);   // 在线表命名优先
        Assert.Equal("TOY_2000GT_69", existing.Model);       // 本地表补 model

        Assert.True(catalog.TryGet(4282, out var added));
        Assert.Equal("2024 Ferrari F80", added.Name);
        Assert.Equal(string.Empty, added.Model);
    }

    [Fact]
    public void LocalOnlyNamesAreConvertedToYearFirst()
    {
        var local = Path.Combine(_root, "car_ids.json");
        File.WriteAllText(local, """
        {
          "4263": { "model": "TOY_GR_GT", "name": "GR GT (Prototype) 25", "version": "FH6" }
        }
        """);

        var catalog = CarCatalog.LoadMerged([local], GameTitle.FH6);
        Assert.True(catalog.TryGet(4263, out var car));
        Assert.Equal("2025 GR GT (Prototype)", car.Name);

        Assert.Equal("1969 Toyota 2000GT", CarCatalog.NormalizeName("Toyota 2000GT 69"));
        Assert.Equal("1969 Toyota 2000GT", CarCatalog.NormalizeName("1969 Toyota 2000GT"));
    }

    [Fact]
    public void IgnoresBrokenFiles()
    {
        var broken = Path.Combine(_root, "broken.json");
        File.WriteAllText(broken, "not json");

        var catalog = CarCatalog.LoadMerged([broken]);
        Assert.Equal(0, catalog.Count);
    }

    [Fact]
    public void UserUpdatedTableOverridesBundledOnlineTable()
    {
        var user = Path.Combine(_root, "user-gitee.json");
        File.WriteAllText(user, """
        { "fh6": { "247": "2025 User Updated Name" } }
        """);
        var local = Path.Combine(_root, "car_ids.json");
        File.WriteAllText(local, """
        { "247": { "model": "TOY_2000GT_69", "name": "Toyota 2000GT 69", "version": "FH5, FH6" } }
        """);
        var bundled = Path.Combine(_root, "bundled-gitee.json");
        File.WriteAllText(bundled, """
        { "fh6": { "247": "1969 Toyota 2000GT" } }
        """);

        // CandidateDirectories 的顺序：用户目录 → 程序目录 → 仓库 data
        var catalog = CarCatalog.LoadMerged([user, local, bundled]);

        Assert.True(catalog.TryGet(247, out var car));
        Assert.Equal("2025 User Updated Name", car.Name); // 先加载的在线表（用户更新）优先
        Assert.Equal("TOY_2000GT_69", car.Model);
        Assert.Equal("FH5, FH6", car.Version);
    }

    [Fact]
    public void UserDataDirectoryIsSearchedBeforeInstallDirectory()
    {
        var dirs = CarCatalog.CandidateDirectories().ToList();
        var user = dirs.IndexOf(CarCatalog.UserDataDirectory);
        var baseDir = dirs.IndexOf(AppContext.BaseDirectory);
        Assert.True(user >= 0);
        Assert.True(baseDir > user, "用户更新目录必须先于程序目录");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
