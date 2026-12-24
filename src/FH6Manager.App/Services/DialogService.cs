using System.Windows;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using Microsoft.Win32;

namespace FH6Manager.App.Services;

public sealed class DialogService : IDialogService
{
    public IReadOnlyList<string>? PickLiveryArchives(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择涂装压缩包",
            Filter = "涂装压缩包 (*.zip;*.7z;*.rar;*.tar)|*.zip;*.7z;*.rar;*.tar|所有文件 (*.*)|*.*",
            Multiselect = true,
        };

        return dialog.ShowDialog(owner) == true ? dialog.FileNames : null;
    }

    public IReadOnlyList<LiveryPackage>? ShowImportPreview(
        Window owner, IReadOnlyList<LiveryPackage> packages, IReadOnlyList<string> errors, CarCatalog catalog,
        string containersRoot)
    {
        var preview = new ImportPreviewWindow(packages, errors, catalog, containersRoot) { Owner = owner };
        if (preview.ShowDialog() != true) return null;
        return preview.Items.Where(i => i.IsSelected).Select(i => i.Package).ToList();
    }

    public string? PickExportFolder(Window owner)
    {
        var dialog = new OpenFolderDialog { Title = "选择导出目录" };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    public string? PickExportFile(Window owner, string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出涂装压缩包",
            Filter = "涂装压缩包 (*.zip)|*.zip",
            FileName = suggestedFileName,
            AddExtension = true,
            OverwritePrompt = true,
        };

        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    public void Info(Window owner, string message, string title) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void Warning(Window owner, string message, string title) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);

    public void Error(Window owner, string message, string title) =>
        MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
}
