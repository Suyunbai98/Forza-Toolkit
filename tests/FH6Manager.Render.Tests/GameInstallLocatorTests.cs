using FH6Manager.Render.Discovery;
using Xunit;

namespace FH6Manager.Render.Tests;

public sealed class GameInstallLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6_loc_" + Guid.NewGuid().ToString("N"));

    public GameInstallLocatorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* 忽略 */ }
    }

    [Fact]
    public void ParsesSteamLibraryFoldersVdf()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0" { "path" "C:\\Program Files (x86)\\Steam" }
                "1" { "path" "E:\\SteamLibrary" }
            }
            """;

        var libs = GameInstallLocator.ParseSteamLibraryFoldersVdf(vdf);
        Assert.Equal(2, libs.Count);
        Assert.Equal(@"C:\Program Files (x86)\Steam", libs[0]);
        Assert.Equal(@"E:\SteamLibrary", libs[1]);
    }

    [Fact]
    public void ExcludesFh5AndNormalizesXboxContentLayout()
    {
        var fh5 = Path.Combine(_root, "Forza Horizon 5", "Content", "media", "Cars");
        Directory.CreateDirectory(fh5);
        File.WriteAllBytes(Path.Combine(fh5, "CAR.zip"), [0x50, 0x4B, 0x03, 0x04]);
        Assert.Null(GameInstallLocator.InspectCandidate(Path.Combine(_root, "Forza Horizon 5"), "test"));

        var fh6Root = Path.Combine(_root, "Forza Horizon 6");
        var fh6Cars = Path.Combine(fh6Root, "Content", "media", "Cars");
        Directory.CreateDirectory(fh6Cars);
        File.WriteAllBytes(Path.Combine(fh6Cars, "FER_F80_25.zip"), [0x50, 0x4B, 0x03, 0x04]);

        var info = GameInstallLocator.InspectCandidate(fh6Root, "test");
        Assert.NotNull(info);
        Assert.True(info!.IsReadable);
        Assert.Equal(1, info.CarZipCount);
        Assert.Equal(fh6Cars, info.CarsDirectory);

        // 非 ZIP 魔数标记为不可读
        File.WriteAllBytes(Path.Combine(fh6Cars, "FER_F80_25.zip"), [0x00, 0x00, 0x00, 0x00]);
        var blocked = GameInstallLocator.InspectCandidate(fh6Root, "test");
        Assert.NotNull(blocked);
        Assert.False(blocked!.IsReadable);
    }
}
