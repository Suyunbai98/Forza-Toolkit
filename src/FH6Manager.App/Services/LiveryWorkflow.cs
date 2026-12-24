using System.IO;
using System.Windows;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;

namespace FH6Manager.App.Services;

public sealed record LiveryImportReport(int Succeeded, int Failed, int ReadErrors, int Total);

/// <summary>涂装导入/导出的业务编排：对话框之外不依赖具体窗口，便于复用与测试。</summary>
public interface ILiveryWorkflow
{
    Task<LiveryImportReport?> ImportAsync(Window owner, SaveProfile profile);
    Task<string?> ExportManyAsync(Window owner, IReadOnlyList<LiveryItem> items);
    Task<string?> ExportOneAsync(Window owner, LiveryItem item);
}

public sealed class LiveryWorkflow : ILiveryWorkflow
{
    private readonly IDialogService _dialogs;

    public LiveryWorkflow(IDialogService dialogs) => _dialogs = dialogs;

    public async Task<LiveryImportReport?> ImportAsync(Window owner, SaveProfile profile)
    {
        var files = _dialogs.PickLiveryArchives(owner);
        if (files is null || files.Count == 0) return null;

        var (packages, errors, catalog) = await Task.Run(() =>
        {
            var catalog = CarCatalog.LoadDefault(profile.Location.Game);
            var packages = new List<LiveryPackage>();
            var errors = new List<string>();

            foreach (var file in files)
            {
                var read = LiveryArchive.Read(file);
                packages.AddRange(read.Packages);
                errors.AddRange(read.Errors);
            }

            return (packages, errors, catalog);
        });

        if (packages.Count == 0)
        {
            var detail = errors.Count > 0 ? "\n\n" + string.Join("\n", errors.Take(6)) : string.Empty;
            _dialogs.Warning(owner, "未读取到涂装。" + detail, "导入");
            return null;
        }

        var selected = _dialogs.ShowImportPreview(owner, packages, errors, catalog);
        if (selected is null) return null;

        if (SaveLocator.IsGameRunning())
        {
            _dialogs.Warning(owner, "游戏正在运行，请先退出游戏再导入。", "导入");
            return null;
        }

        var (ok, failed) = await Task.Run(() =>
        {
            var ok = 0;
            var failed = new List<string>();

            foreach (var package in selected)
            {
                try
                {
                    LiveryArchive.Import(package, profile.Location);
                    ok++;
                }
                catch (Exception ex)
                {
                    failed.Add($"{package.FolderName}: {ex.Message}");
                }
            }

            return (ok, failed);
        });

        var message = $"导入完成：成功 {ok} 个";
        if (failed.Count > 0) message += $"，失败 {failed.Count} 个\n\n{string.Join("\n", failed.Take(6))}";
        if (errors.Count > 0) message += $"\n\n另有 {errors.Count} 个文件读取失败。";

        _dialogs.Info(owner, message, "导入");
        return new LiveryImportReport(ok, failed.Count, errors.Count, packages.Count);
    }

    public async Task<string?> ExportManyAsync(Window owner, IReadOnlyList<LiveryItem> items)
    {
        if (items.Count == 0)
        {
            _dialogs.Info(owner, "请先在列表中选择要导出的涂装（可按住 Ctrl / Shift 多选）。", "批量导出");
            return null;
        }

        var folder = _dialogs.PickExportFolder(owner);
        if (folder is null) return null;

        try
        {
            var written = await Task.Run(() => LiveryArchive.ExportMany(items, folder));
            _dialogs.Info(owner, $"导出完成：{written.Count} 个压缩包\n{folder}", "批量导出");
            return $"已导出 {written.Count} 个涂装 → {folder}";
        }
        catch (Exception ex)
        {
            _dialogs.Error(owner, ex.Message, "导出失败");
            return null;
        }
    }

    public async Task<string?> ExportOneAsync(Window owner, LiveryItem item)
    {
        var destination = _dialogs.PickExportFile(owner, LiveryArchive.SuggestFileName(item));
        if (destination is null) return null;

        try
        {
            var path = await Task.Run(() => LiveryArchive.Export(item, destination));
            var size = new FileInfo(path).Length;
            return $"已导出 {Path.GetFileName(path)}（{size / 1024.0:0.0} KB）";
        }
        catch (Exception ex)
        {
            _dialogs.Error(owner, ex.Message, "导出失败");
            return null;
        }
    }
}
