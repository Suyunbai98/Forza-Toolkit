using System.Diagnostics;
using System.IO;
using System.Windows;
using FH6Manager.Core.Backup;
using Microsoft.Win32;

namespace FH6Manager.App;

public partial class BackupWindow : Window
{
    private readonly SaveProfile _profile;
    private readonly BackupService _service = new();
    private bool _busy;

    public BackupWindow(SaveProfile profile)
    {
        InitializeComponent();
        _profile = profile;

        ProfileText.Text = $"{profile.DisplayName} · 容器 {profile.ContainerCount} 个";
        PathText.Text = profile.Location.ContainersRoot;

        Loaded += (_, _) =>
        {
            AppendLog($"存档：{profile.Location.ContainersRoot}");
            AppendLog("单槽位模式：备份成功后会替换旧压缩包；恢复前会自动保存当前状态快照。");
            RefreshState();
        };
    }

    private void RefreshState()
    {
        var summary = _service.Get(_profile.Key);
        if (summary is null)
        {
            BackupText.Text = "还没有备份";
            BackupDetail.Text = "备份压缩包会保存在：\n" + _service.ArchivePath(_profile.Key);
        }
        else
        {
            BackupText.Text = $"上次备份：{summary.Manifest.CreatedAt:yyyy-MM-dd HH:mm:ss}";
            BackupDetail.Text =
                $"{summary.Manifest.FileCount} 个文件 · 原始 {summary.Manifest.TotalBytes / 1024.0 / 1024:0.0} MB · " +
                $"压缩包 {summary.ArchiveBytes / 1024.0 / 1024:0.0} MB · 指纹 {summary.Manifest.Fingerprint}\n{summary.ArchivePath}";
        }

        WarningText.Visibility = _profile.GameRunning ? Visibility.Visible : Visibility.Collapsed;
        WarningText.Text = "游戏正在运行：建议先退出游戏再备份/恢复，避免抓到写了一半的存档。";
    }

    private async void OnBackupClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        AppendLog("开始备份（同一存档会覆盖上一次压缩包）…");

        try
        {
            var summary = await Task.Run(() => _service.Create(_profile, AppendLog));
            AppendLog($"备份完成：{summary.Manifest.FileCount} 个文件，压缩包 {summary.ArchiveBytes / 1024.0 / 1024:0.0} MB");
            AppendLog("校验：" + _service.Verify(_profile.Key));
            RefreshState();
        }
        catch (Exception ex)
        {
            AppendLog("备份失败：" + ex.Message);
            MessageBox.Show(this, ex.Message, "备份失败", MessageBoxButton.OK, MessageBoxImage.Error);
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
            var result = await Task.Run(() => _service.Verify(_profile.Key));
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

        var summary = _service.Get(_profile.Key);
        if (summary is null)
        {
            MessageBox.Show(this, "还没有备份可恢复。", "恢复", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (_profile.GameRunning)
        {
            MessageBox.Show(this, "游戏正在运行，请先退出游戏。", "恢复", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(this,
            $"将用备份（{summary.Manifest.CreatedAt:yyyy-MM-dd HH:mm}）覆盖当前存档：\n\n{_profile.Location.ContainersRoot}\n\n" +
            "恢复采用镜像模式（备份里没有的容器会被删除），恢复后逐个文件比对哈希，必须与备份完全一致。\n\n确定继续？",
            "恢复存档", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _service.Restore(_profile, AppendLog));
            AppendLog($"恢复完成：写入 {result.Copied}，删除 {result.Deleted}，比对 {result.Verified} 个文件全部一致");
            AppendLog("恢复前快照：" + result.PreRestoreArchive);
            RefreshState();
            MessageBox.Show(this, "恢复完成，存档文件已与备份逐字节一致。", "恢复",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppendLog("恢复失败：" + ex.Message);
            MessageBox.Show(this, ex.Message, "恢复失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_service.Get(_profile.Key) is null)
        {
            MessageBox.Show(this, "还没有备份可导出。", "导出", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "导出备份压缩包",
            Filter = "ZIP 压缩包 (*.zip)|*.zip",
            FileName = Path.GetFileName(_service.ArchivePath(_profile.Key)),
            AddExtension = true,
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var path = _service.Export(_profile.Key, dialog.FileName);
            AppendLog($"已导出备份 → {path}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "导出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_service.Root);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_service.Root}\"") { UseShellExecute = true });
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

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
