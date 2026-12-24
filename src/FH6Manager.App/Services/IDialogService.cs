using System.Windows;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;

namespace FH6Manager.App.Services;

/// <summary>把 MainWindow 里的对话框与提示集中到可替换的服务，便于 ViewModel/流程复用与测试。</summary>
public interface IDialogService
{
    IReadOnlyList<string>? PickLiveryArchives(Window owner);

    IReadOnlyList<LiveryPackage>? ShowImportPreview(
        Window owner, IReadOnlyList<LiveryPackage> packages, IReadOnlyList<string> errors, CarCatalog catalog,
        string containersRoot);

    string? PickExportFolder(Window owner);

    string? PickExportFile(Window owner, string suggestedFileName);

    void Info(Window owner, string message, string title);

    void Warning(Window owner, string message, string title);

    void Error(Window owner, string message, string title);
}
