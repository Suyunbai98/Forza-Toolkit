using System.IO;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;

namespace FH6Manager.App.ViewModels;

/// <summary>构造导入预览项：标记已存在（将覆盖）与同批次重复目录，并决定默认勾选。</summary>
public static class ImportPreviewBuilder
{
    public static List<ImportPreviewItem> Build(
        IReadOnlyList<LiveryPackage> packages, CarCatalog catalog, string? containersRoot)
    {
        var duplicateFolders = packages
            .GroupBy(p => p.FolderName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedDuplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        return packages.Select(p =>
        {
            catalog.TryGet(p.CarId, out var car);
            var willOverwrite = !string.IsNullOrWhiteSpace(containersRoot) &&
                                Directory.Exists(Path.Combine(containersRoot!, p.FolderName));
            var isDuplicate = duplicateFolders.Contains(p.FolderName);
            var item = new ImportPreviewItem(p, car?.Name, car?.Model, willOverwrite, isDuplicate);
            if (isDuplicate)
                item.IsSelected = selectedDuplicates.Add(p.FolderName); // 重复目录默认只勾选第一项
            return item;
        }).ToList();
    }
}
