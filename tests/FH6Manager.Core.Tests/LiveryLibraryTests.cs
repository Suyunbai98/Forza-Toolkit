using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.Core.Tests;

public class LiveryLibraryTests
{
    [Theory]
    [InlineData("Livery_0568_20261104013836", true)]
    [InlineData("Livery_4266_20260908145846", true)]
    [InlineData("BaseLivery_0295_m5_20261018152825", false)]
    [InlineData("SoulBoundLivery_2544_20261020153934", false)]
    [InlineData("Livery_568_20261104013836", false)]
    [InlineData("Livery_0568_20261104", false)]
    [InlineData("Tuning_4198_20261019051009", false)]
    public void OnlyPlayerLiveryNamesMatch(string name, bool expected)
    {
        Assert.Equal(expected, LiveryLibrary.TryParseName(name, out _, out _));
    }

    [Fact]
    public void ParsesCarIdAndTimestamp()
    {
        Assert.True(LiveryLibrary.TryParseName("Livery_0568_20261104013836", out var car, out var created));
        Assert.Equal(568, car);
        Assert.Equal(new DateTime(2026, 11, 4, 1, 38, 36), created.DateTime);
    }

    [Fact]
    public void CarCatalogHandlesBomAndFallback()
    {
        var path = Path.Combine(Path.GetTempPath(), $"car_ids_{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "\uFEFF{\"247\":{\"model\":\"TOY_2000GT_69\",\"name\":\"Toyota 2000GT 69\",\"version\":\"FH5, FH6\"}}");

        try
        {
            var catalog = CarCatalog.Load(path);
            Assert.Equal(1, catalog.Count);
            Assert.True(catalog.TryGet(247, out var car));
            Assert.Equal("1969 Toyota 2000GT", car.Name);
            Assert.Equal("TOY_2000GT_69", car.Model);
            Assert.Equal("Car #999", catalog.DisplayName(999));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
