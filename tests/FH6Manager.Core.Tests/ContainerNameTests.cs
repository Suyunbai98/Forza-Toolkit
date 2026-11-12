using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public class ContainerNameTests
{
    [Theory]
    [InlineData("Tuning_4198_20261019051009", ContainerKind.Tuning, 4198, null, 2026, 10, 19)]
    [InlineData("Livery_2175_20261018175530", ContainerKind.Livery, 2175, null, 2026, 10, 18)]
    [InlineData("SoulBoundLivery_2544_20261020153934", ContainerKind.SoulBoundLivery, 2544, null, 2026, 10, 20)]
    public void ParsesCarContainers(string raw, ContainerKind kind, int car, string? slot, int y, int mo, int d)
    {
        var parsed = ContainerName.Parse(raw);
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(car, parsed.CarOrdinal);
        Assert.Equal(slot, parsed.Slot);
        Assert.NotNull(parsed.CreatedAt);
        Assert.Equal(y, parsed.CreatedAt!.Value.Year);
        Assert.Equal(mo, parsed.CreatedAt!.Value.Month);
        Assert.Equal(d, parsed.CreatedAt!.Value.Day);
    }

    [Fact]
    public void ParsesBaseLiverySlot()
    {
        var parsed = ContainerName.Parse("BaseLivery_0295_m5_20261018152825");
        Assert.Equal(ContainerKind.BaseLivery, parsed.Kind);
        Assert.Equal(295, parsed.CarOrdinal);
        Assert.Equal("m5", parsed.Slot);
        Assert.Equal(2026, parsed.CreatedAt!.Value.Year);
    }

    [Fact]
    public void ParsesUnknownSuffixWithoutThrowing()
    {
        var parsed = ContainerName.Parse("BaseLivery_3760_u1c0048ad00ffffffff");
        Assert.Equal(ContainerKind.BaseLivery, parsed.Kind);
        Assert.Equal(3760, parsed.CarOrdinal);
        Assert.Equal("u1c0048ad00ffffffff", parsed.Slot);
        Assert.Null(parsed.CreatedAt);
    }

    [Fact]
    public void ParsesProfileAndEstate()
    {
        Assert.Equal(ContainerKind.Profile, ContainerName.Parse("User_901F5D2EBA854_Backup").Kind);
        Assert.Equal("901F5D2EBA854", ContainerName.Parse("User_901F5D2EBA854").OwnerId);
        Assert.Equal(ContainerKind.Estate, ContainerName.Parse("Estate_b911146b-f8e3-4087-aa1c-4768afd6e1fc").Kind);
        Assert.Equal(ContainerKind.SaveVersion, ContainerName.Parse("SaveVersion").Kind);
    }
}
