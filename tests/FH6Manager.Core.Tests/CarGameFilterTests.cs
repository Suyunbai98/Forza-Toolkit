using FH6Manager.Core.Cars;
using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class CarGameFilterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6game_" + Guid.NewGuid().ToString("N"));

    public CarGameFilterTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void FiltersByGame()
    {
        var local = Path.Combine(_root, "car_ids.json");
        File.WriteAllText(local, """
        {
          "111": { "model": "A", "name": "FH5 Only", "version": "FH5" },
          "222": { "model": "B", "name": "Both Games", "version": "FH5, FH6" },
          "333": { "model": "C", "name": "FH6 Only", "version": "FH6" }
        }
        """);

        var online = Path.Combine(_root, "cars-gitee.json");
        File.WriteAllText(online, """
        {
          "fh5": { "444": "FH5 Online" },
          "fh6": { "555": "FH6 Online" }
        }
        """);

        var fh6 = CarCatalog.LoadMerged([local, online], GameTitle.FH6);
        Assert.Equal(3, fh6.Count);
        Assert.True(fh6.TryGet(222, out _));
        Assert.True(fh6.TryGet(333, out _));
        Assert.True(fh6.TryGet(555, out _));
        Assert.False(fh6.TryGet(111, out _));
        Assert.False(fh6.TryGet(444, out _));

        var fh5 = CarCatalog.LoadMerged([local, online], GameTitle.FH5);
        Assert.Equal(3, fh5.Count);
        Assert.True(fh5.TryGet(111, out _));
        Assert.True(fh5.TryGet(222, out _));
        Assert.True(fh5.TryGet(444, out _));
        Assert.False(fh5.TryGet(333, out _));
    }

    [Fact]
    public void DetectsGameFromAumid()
    {
        Assert.Equal(GameTitle.FH6, GameTitleExtensions.Detect("Microsoft.ForteBaseGame_8wekyb3d8bbwe!Forzahorizon6"));
        Assert.Equal(GameTitle.FH5, GameTitleExtensions.Detect("Microsoft.SunriseBaseGame_8wekyb3d8bbwe!Forzahorizon5"));
        Assert.Equal(GameTitle.Unknown, GameTitleExtensions.Detect("something-else"));
    }

    [Fact]
    public void ValidatesOnlineTable()
    {
        var ok = """
        { "fh6": { "1": "A", "2": "B" } }
        """;
        Assert.False(CarTableUpdater.Validate(ok, out _, out _)); // 少于 600 条

        var entries = string.Join(",", Enumerable.Range(1, 620).Select(i => $"\"{i}\":\"Car {i}\""));
        var big = "{ \"fh6\": { " + entries + " } }";
        Assert.True(CarTableUpdater.Validate(big, out var count, out var error), error);
        Assert.Equal(620, count);

        Assert.False(CarTableUpdater.Validate("{ \"fh5\": {} }", out _, out _));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
