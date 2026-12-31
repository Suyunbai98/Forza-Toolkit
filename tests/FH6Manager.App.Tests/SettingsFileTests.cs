using System.IO;
using FH6Manager.App.Services;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class SettingsFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6set_" + Guid.NewGuid().ToString("N"));

    private string Path_ => Path.Combine(_root, "settings.json");

    public SettingsFileTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void SaveThenLoadRoundTrips()
    {
        var file = new SettingsFile(Path_);

        Assert.True(file.Save(new AppSettings { Theme = "Light" }));
        Assert.Null(file.LastError);
        Assert.True(File.Exists(Path_));

        var loaded = file.Load();
        Assert.Equal("Light", loaded.Theme);
        Assert.Null(file.LastError);
    }

    [Fact]
    public void SaveKeepsPreviousVersionAsBackup()
    {
        var file = new SettingsFile(Path_);

        Assert.True(file.Save(new AppSettings { Theme = "Dark" }));
        Assert.True(file.Save(new AppSettings { Theme = "Light" }));

        Assert.True(File.Exists(Path_ + ".bak"));
        Assert.Contains("\"theme\": \"Dark\"", File.ReadAllText(Path_ + ".bak"));
        Assert.Contains("\"theme\": \"Light\"", File.ReadAllText(Path_));
    }

    [Fact]
    public void CorruptFileIsPreservedAndDefaultsAreUsed()
    {
        File.WriteAllText(Path_, "{ not valid json");
        var file = new SettingsFile(Path_);

        var loaded = file.Load();

        Assert.Equal("Dark", loaded.Theme);
        Assert.False(string.IsNullOrWhiteSpace(file.LastError));
        Assert.Contains("备份", file.LastError);
        Assert.False(File.Exists(Path_));

        var corrupt = Directory.GetFiles(_root, "settings.json.corrupt-*");
        Assert.Single(corrupt);
        Assert.Equal("{ not valid json", File.ReadAllText(corrupt[0]));
    }

    [Fact]
    public void SaveFailureReportsReasonAndLeavesNoTempFile()
    {
        // 在目标路径上放一个目录，让替换必然失败
        Directory.CreateDirectory(Path_);
        var file = new SettingsFile(Path_);

        Assert.False(file.Save(new AppSettings()));

        Assert.False(string.IsNullOrWhiteSpace(file.LastError));
        Assert.Contains("保存设置失败", file.LastError);
        Assert.Contains(Path_, file.LastError);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp-*"));
    }

    [Fact]
    public void LoadMissingFileUsesDefaultsWithoutError()
    {
        var file = new SettingsFile(Path_);
        var loaded = file.Load();

        Assert.Equal("Dark", loaded.Theme);
        Assert.False(loaded.CompactLiveryBadges);
        Assert.Null(file.LastError);
    }

    [Fact]
    public void CompactLiveryBadgesRoundTripsAndSidebarStateIsNotPersisted()
    {
        var file = new SettingsFile(Path_);

        Assert.True(file.Save(new AppSettings { Theme = "Light", CompactLiveryBadges = true }));
        var loaded = file.Load();
        Assert.True(loaded.CompactLiveryBadges);
        Assert.Equal("Light", loaded.Theme);

        Assert.True(file.Save(new AppSettings { Theme = "Dark", CompactLiveryBadges = false }));
        var reloaded = file.Load();
        Assert.False(reloaded.CompactLiveryBadges);

        Assert.DoesNotContain(typeof(AppSettings).GetProperties(),
            p => p.Name.Contains("Sidebar", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SoftwareRenderingRoundTripsAndDefaultsToFalse()
    {
        var file = new SettingsFile(Path_);
        Assert.False(file.Load().SoftwareRendering);

        Assert.True(file.Save(new AppSettings { SoftwareRendering = true }));
        Assert.True(file.Load().SoftwareRendering);

        Assert.True(file.Save(new AppSettings { SoftwareRendering = false }));
        Assert.False(file.Load().SoftwareRendering);
    }

    [Fact]
    public void LiveryDoubleClickActionDefaultsToViewLarge()
    {
        var defaults = new AppSettings();
        Assert.Equal("ViewLarge", defaults.LiveryDoubleClickAction);

        var file = new SettingsFile(Path_);
        Assert.Equal("ViewLarge", file.Load().LiveryDoubleClickAction);
    }

    [Fact]
    public void LiveryDoubleClickActionRoundTripsAndHandlesLegacyOrInvalidValues()
    {
        var file = new SettingsFile(Path_);

        Assert.True(file.Save(new AppSettings { LiveryDoubleClickAction = "View3D" }));
        Assert.Equal("View3D", file.Load().LiveryDoubleClickAction);

        Assert.True(file.Save(new AppSettings { LiveryDoubleClickAction = "ViewLarge" }));
        Assert.Equal("ViewLarge", file.Load().LiveryDoubleClickAction);

        // 旧版 settings.json 缺少 liveryDoubleClickAction 字段时应回退到 ViewLarge
        File.WriteAllText(Path_, """{"theme":"Dark","compactLiveryBadges":false}""");
        var legacy = file.Load();
        Assert.Null(file.LastError);
        Assert.Equal("ViewLarge", legacy.LiveryDoubleClickAction);

        // 空值或未知值同样规范化为 ViewLarge
        File.WriteAllText(Path_, """{"theme":"Dark","liveryDoubleClickAction":"UnknownAction"}""");
        Assert.Equal("ViewLarge", file.Load().LiveryDoubleClickAction);

        File.WriteAllText(Path_, """{"theme":"Dark","liveryDoubleClickAction":null}""");
        Assert.Equal("ViewLarge", file.Load().LiveryDoubleClickAction);
    }

    [Fact]
    public async Task ConcurrentSaveAndDebouncedSaveLeaveNoTempFilesAndValidJson()
    {
        var file = new SettingsFile(Path_);
        var failures = 0;

        // 100 次多线程并发 Save 压测：锁保护下必须零失败、零 .tmp 残留、最终 JSON 可完整反序列化。
        var tasks = Enumerable.Range(0, 100).Select(i => Task.Run(() =>
        {
            var ok = file.Save(new AppSettings
            {
                Theme = (i % 2 == 0) ? "Dark" : "Light",
                CompactLiveryBadges = (i % 3 == 0),
                SoftwareRendering = (i % 5 == 0),
            });
            if (!ok) Interlocked.Increment(ref failures);
        })).ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(0, failures);
        Assert.Null(file.LastError);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp-*"));
        var loaded = file.Load();
        Assert.Null(file.LastError);
        Assert.Contains(loaded.Theme, new[] { "Dark", "Light" });
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
