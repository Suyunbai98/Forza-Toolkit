using System.IO;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class ImportPreviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6prev_" + Guid.NewGuid().ToString("N"));

    private static LiveryPackage Package(string folder, string prefix, int car, string source = "a.zip") =>
        new(source, folder, prefix, [], "Title", "Author", null, car, car, null, 100,
            null, null, [new LiveryPackageFile("C_livery", 10)]);

    [Fact]
    public void MarksOverwriteAndDuplicatesAndSelectsOnlyFirstDuplicate()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Livery_0001_20260101000000"));
        var existing = "Livery_0001_20260101000000";
        var unique = "Livery_0002_20260101000000";
        var packages = new[]
        {
            Package(existing, "a/" + existing, 1, "a.zip"),
            Package(existing, "b/" + existing, 2, "b.zip"),
            Package(unique, unique, 3, "c.zip"),
        };

        var items = ImportPreviewBuilder.Build(packages, CarCatalog.Empty, _root);

        Assert.True(items[0].WillOverwrite);
        Assert.True(items[1].WillOverwrite);
        Assert.False(items[2].WillOverwrite);
        Assert.True(items[0].IsDuplicateInBatch);
        Assert.True(items[1].IsDuplicateInBatch);
        Assert.False(items[2].IsDuplicateInBatch);
        Assert.True(items[0].IsSelected);
        Assert.False(items[1].IsSelected);
        Assert.True(items[2].IsSelected);
        Assert.Contains("a.zip", items[0].SourceText);
        Assert.NotEqual(items[0].SourceText, items[1].SourceText);
    }

    [Fact]
    public void WithoutRootOrDuplicatesAllItemsAreSelectedAndNoOverwrite()
    {
        var packages = new[]
        {
            Package("Livery_0001_20260101000000", "Livery_0001_20260101000000", 1),
            Package("Livery_0002_20260101000000", "Livery_0002_20260101000000", 2),
        };

        var items = ImportPreviewBuilder.Build(packages, CarCatalog.Empty, null);

        Assert.All(items, i => Assert.True(i.IsSelected));
        Assert.All(items, i => Assert.False(i.WillOverwrite));
        Assert.All(items, i => Assert.False(i.IsDuplicateInBatch));
    }

    [Fact]
    public void IsSelectedRaisesPropertyChanged()
    {
        var item = new ImportPreviewItem(
            Package("Livery_0001_20260101000000", "Livery_0001_20260101000000", 1), "Car", "Model");
        var changed = new List<string?>();
        item.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        item.IsSelected = false;

        Assert.False(item.IsSelected);
        Assert.Contains(nameof(ImportPreviewItem.IsSelected), changed);
    }

    [Fact]
    public void AppliedFilterNeverTreatsUnknownAsUnapplied()
    {
        Assert.True(MainViewModel.MatchesAppliedFilter(0, null));
        Assert.False(MainViewModel.MatchesAppliedFilter(1, null));
        Assert.False(MainViewModel.MatchesAppliedFilter(2, null));

        Assert.True(MainViewModel.MatchesAppliedFilter(1, true));
        Assert.False(MainViewModel.MatchesAppliedFilter(2, true));

        Assert.True(MainViewModel.MatchesAppliedFilter(2, false));
        Assert.False(MainViewModel.MatchesAppliedFilter(1, false));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}