using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Save;
using Microsoft.Win32;

namespace FH6Manager.App.Views;

public partial class BackupView : UserControl
{
    private SaveProfile? _profile;
    private readonly BackupService _service = new();
    private bool _busy;

    public BackupView()
    {
        InitializeComponent();
        UpdateActionButtons();
    }

    public bool IsBusy => _busy;

    public void SetProfile(SaveProfile? profile)
    {
        _profile = profile;

        if (profile is null)
        {
            ProfileText.Text = "未选择存档";
            PathText.Text = string.Empty;
            BackupText.Text = "没有可用存档";
            BackupDetail.Text = string.Empty;
            WarningText.Visibility = Visibility.Collapsed;
            RollbackWarningBanner.Visibility = Visibility.Collapsed;
            UpdateActionButtons();
            return;
        }

        ProfileText.Text = profile.DisplayName + " · 容器 " + profile.ContainerCount + " 个";
        PathText.Text = profile.Location.ContainersRoot;
        RefreshState(profile);
        UpdateActionButtons();
    }

    private void RefreshState(SaveProfile? profile = null)
    {
        profile ??= _profile;
        if (profile is null) return;

        var summary = _service.Get(profile.Key);
        if (summary is null)
        {
            BackupText.Text = "还没有备份";
            BackupDetail.Text = "备份压缩包会保存在：\n" + _service.ArchivePath(profile.Key);
        }
        else
        {
            BackupText.Text = $"上次备份：{summary.Manifest.CreatedAt:yyyy-MM-dd HH:mm:ss}";
            BackupDetail.Text =
                $"{summary.Manifest.FileCount} 个文件 · 原始 {summary.Manifest.TotalBytes / 1024.0 / 1024:0.0} MB · " +
                $"压缩包 {summary.ArchiveBytes / 1024.0 / 1024:0.0} MB · 指纹 {summary.Manifest.Fingerprint}\n{summary.ArchivePath}";
        }

        WarningText.Visibility = SaveLocator.IsGameRunning() ? Visibility.Visible : Visibility.Collapsed;
        WarningText.Text = "游戏正在运行：建议先退出游戏再备份/恢复，避免抓到写了一半的存档。";

        UpdateRollbackWarning(profile);
    }

    private void UpdateRollbackWarning(SaveProfile profile)
    {
        try
        {
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.Location.ContainersRoot));
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
            {
                var rollbacks = Directory.EnumerateDirectories(parent, ".fh6restore-*.rollback")
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToList();
                if (rollbacks.Count > 0)
                {
                    RollbackWarningText.Text =
                        $"检测到未完成的恢复残留目录（{string.Join("、", rollbacks)}）。" +
                        "请点击右下角「打开文件夹」查看备份目录中的 .prerestore.zip 快照并核对存档完整性。";
                    RollbackWarningBanner.Visibility = Visibility.Visible;
                    return;
                }
            }
        }
        catch (Exception)
        {
            // 检测失败不影响主流程
        }

        RollbackWarningBanner.Visibility = Visibility.Collapsed;
    }

    private async void OnBackupClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _profile is not { } profile) return;

        var allowWhileRunning = false;
        if (SaveLocator.IsGameRunning())
        {
            var confirm = MessageBox.Show(Window.GetWindow(this)!,
                "检测到游戏正在运行。\n\n建议先关闭游戏再执行备份，避免抓到写了一半的存档容器。\n是否仍要继续备份？",
                "游戏正在运行", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
            allowWhileRunning = true;
        }

        SetBusy(true);
        AppendLog("开始备份（同一存档会覆盖上一次压缩包）…");

        try
        {
            var (summary, verify) = await Task.Run(() =>
            {
                var created = _service.Create(profile, AppendLog, allowWhileRunning);
                var checkedResult = _service.Verify(profile.Key);
                return (created, checkedResult);
            });
            AppendLog($"备份完成：{summary.Manifest.FileCount} 个文件，压缩包 {summary.ArchiveBytes / 1024.0 / 1024:0.0} MB");
            AppendLog("校验：" + verify);
            RefreshState();
        }
        catch (Exception ex)
        {
            AppendLog("备份失败：" + ex.Message);
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "备份失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnVerifyClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _profile is not { } profile) return;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _service.Verify(profile.Key));
            AppendLog("校验结果：" + result);
            foreach (var error in result.Errors) AppendLog("  " + error);
        }
        catch (Exception ex)
        {
            AppendLog("校验失败：" + ex.Message);
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "校验失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _profile is not { } profile) return;

        var summary = _service.Get(profile.Key);
        if (summary is null)
        {
            MessageBox.Show(Window.GetWindow(this)!, "还没有备份可恢复。", "恢复", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (SaveLocator.IsGameRunning())
        {
            MessageBox.Show(Window.GetWindow(this)!, "游戏正在运行，请先退出游戏。", "恢复", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(Window.GetWindow(this)!,
            $"将用备份（{summary.Manifest.CreatedAt:yyyy-MM-dd HH:mm}）覆盖当前存档：\n\n{profile.Location.ContainersRoot}\n\n" +
            "恢复采用镜像模式（备份里没有的容器会被删除），恢复后逐个文件比对哈希，必须与备份完全一致。\n\n确定继续？",
            "恢复存档", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _service.Restore(profile, AppendLog));

            if (result.Outcome == RestoreOutcome.Success)
            {
                AppendLog($"恢复完成：写入 {result.Copied}，删除 {result.Deleted}，比对 {result.Verified} 个文件全部一致");
                AppendLog("恢复前快照：" + result.PreRestoreArchive);
                RefreshState();
                if (DataContext is MainViewModel vm)
                    await vm.ReloadAfterCatalogUpdateAsync();
                MessageBox.Show(Window.GetWindow(this)!, "恢复完成，存档文件已与备份逐字节一致。", "恢复",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (result.Outcome == RestoreOutcome.RolledBack)
            {
                AppendLog("恢复失败，已自动回滚：" + result.Error);
                AppendLog("恢复前快照：" + result.PreRestoreArchive);
                RefreshState();
                MessageBox.Show(Window.GetWindow(this)!,
                    "恢复失败，已自动回滚到恢复前状态，存档未被改动。\n\n" +
                    $"原因：{result.Error}\n\n恢复前快照：{result.PreRestoreArchive}",
                    "恢复已回滚", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AppendLog("恢复失败，自动回滚未完成：" + result.Error);
            AppendLog("请用以下快照手动恢复：" + result.PreRestoreArchive);
            RefreshState();
            MessageBox.Show(Window.GetWindow(this)!,
                "恢复失败，且自动回滚未完成，存档可能处于部分恢复状态。\n\n" +
                $"原因：{result.Error}\n\n恢复前快照：{result.PreRestoreArchive}\n" +
                (string.IsNullOrWhiteSpace(result.RecoveryPath) ? "" : $"未还原的旧文件保留在：{result.RecoveryPath}\n") +
                "\n请关闭游戏后，用该快照手动恢复。",
                "恢复失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            AppendLog("恢复失败：" + ex.Message);
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "恢复失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _profile is not { } profile) return;

        try
        {
            if (_service.Get(profile.Key) is null)
            {
                MessageBox.Show(Window.GetWindow(this)!, "还没有备份可导出。", "导出", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "导出备份压缩包",
                Filter = "ZIP 压缩包 (*.zip)|*.zip",
                FileName = Path.GetFileName(_service.ArchivePath(profile.Key)),
                AddExtension = true,
                OverwritePrompt = true,
            };

            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            var path = _service.Export(profile.Key, dialog.FileName);
            AppendLog($"已导出备份 → {path}");
        }
        catch (Exception ex)
        {
            AppendLog("导出失败：" + ex.Message);
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_service.Root);
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(_service.Root);
            using var _ = Process.Start(psi);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "打开目录失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateActionButtons()
    {
        var canAct = !_busy && _profile is not null;
        BackupButton.IsEnabled = canAct;
        VerifyButton.IsEnabled = canAct;
        RestoreButton.IsEnabled = canAct;
        ExportButton.IsEnabled = canAct;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateActionButtons();
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
    }

    private void AppendLog(string message)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => AppendLog(message));
            return;
        }

        LogText.Text += $"[{DateTime.Now:HH:mm:ss}] {message}\n";
    }
}
