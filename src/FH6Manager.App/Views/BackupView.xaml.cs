using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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
    }

    private SaveProfile Profile => _profile ?? throw new InvalidOperationException("未选择存档");

    public void SetProfile(SaveProfile? profile)
    {
        _profile = profile;

        if (profile is null)
        {
            ProfileText.Text = "未选择存档";
            PathText.Text = string.Empty;
            BackupText.Text = "没有可用存档";
            BackupDetail.Text = string.Empty;
            return;
        }

        ProfileText.Text = profile.DisplayName + " · 容器 " + profile.ContainerCount + " 个";
        PathText.Text = profile.Location.ContainersRoot;
        RefreshState();
    }

    private void RefreshState()
    {
        var summary = _service.Get(Profile.Key);
        if (summary is null)
        {
            BackupText.Text = "还没有备份";
            BackupDetail.Text = "备份压缩包会保存在：\n" + _service.ArchivePath(Profile.Key);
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
    }

    private async void OnBackupClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        AppendLog("开始备份（同一存档会覆盖上一次压缩包）…");

        try
        {
            var summary = await Task.Run(() => _service.Create(Profile, AppendLog));
            AppendLog($"备份完成：{summary.Manifest.FileCount} 个文件，压缩包 {summary.ArchiveBytes / 1024.0 / 1024:0.0} MB");
            AppendLog("校验：" + _service.Verify(Profile.Key));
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
        if (_busy) return;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _service.Verify(Profile.Key));
            AppendLog("校验结果：" + result);
            foreach (var error in result.Errors) AppendLog("  " + error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var summary = _service.Get(Profile.Key);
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
            $"将用备份（{summary.Manifest.CreatedAt:yyyy-MM-dd HH:mm}）覆盖当前存档：\n\n{Profile.Location.ContainersRoot}\n\n" +
            "恢复采用镜像模式（备份里没有的容器会被删除），恢复后逐个文件比对哈希，必须与备份完全一致。\n\n确定继续？",
            "恢复存档", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _service.Restore(Profile, AppendLog));

            if (result.Outcome == RestoreOutcome.Success)
            {
                AppendLog($"恢复完成：写入 {result.Copied}，删除 {result.Deleted}，比对 {result.Verified} 个文件全部一致");
                AppendLog("恢复前快照：" + result.PreRestoreArchive);
                RefreshState();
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
        if (_service.Get(Profile.Key) is null)
        {
            MessageBox.Show(Window.GetWindow(this)!, "还没有备份可导出。", "导出", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出备份压缩包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = Path.GetFileName(_service.ArchivePath(Profile.Key)),
            AddExtension = true,
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        try
        {
            var path = _service.Export(Profile.Key, dialog.FileName);
            AppendLog($"已导出备份 → {path}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_service.Root);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_service.Root}\"") { UseShellExecute = true });
    }


    private void SetBusy(bool busy)
    {
        _busy = busy;
        BackupButton.IsEnabled = !busy;
        VerifyButton.IsEnabled = !busy;
        RestoreButton.IsEnabled = !busy;
        ExportButton.IsEnabled = !busy;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => AppendLog(message));
            return;
        }

        LogText.Text += $"[{DateTime.Now:HH:mm:ss}] {message}\n";
    }
}
