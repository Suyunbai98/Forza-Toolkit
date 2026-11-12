using System.Diagnostics;
using System.IO;
using System.Windows;
using FH6Manager.Core.Backup;

namespace FH6Manager.App;

public partial class BackupWindow : Window
{
    private readonly SaveProfile _profile;
    private readonly BackupService _service = new();
    private readonly IProgress<string> _progress;
    private bool _busy;

    public BackupWindow(SaveProfile profile)
    {
        InitializeComponent();
        _profile = profile;
        _progress = new Progress<string>(AppendLog);

        ProfileText.Text = $"{profile.DisplayName} · 容器 {profile.ContainerCount} 个";
        PathText.Text = profile.Location.ContainersRoot;
        Loaded += (_, _) =>
        {
            AppendLog($"存档：{profile.Location.ContainersRoot}");
            AppendLog("单槽位模式：备份成功后会替换旧备份；恢复前会自动保存当前状态快照。");
            RefreshState();
        };
    }

    private void RefreshState()
    {
        var summary = _service.Get(_profile.Key);
        if (summary is null)
        {
            BackupText.Text = "还没有备份";
            BackupDetail.Text = "备份会保存在：\n" + _service.DirectoryFor(_profile.Key);
        }
        else
        {
            BackupText.Text = $"上次备份：{summary.Manifest.CreatedAt:yyyy-MM-dd HH:mm:ss}";
            BackupDetail.Text = $"{summary.Manifest.FileCount} 个文件 · {summary.Manifest.TotalBytes / 1024.0 / 1024:0.0} MB · 指纹 {summary.Manifest.Fingerprint}\n{summary.Directory}";
        }

        WarningText.Visibility = _profile.GameRunning ? Visibility.Visible : Visibility.Collapsed;
        WarningText.Text = "游戏正在运行：建议先退出游戏再备份/恢复，避免抓到写了一半的存档。";
    }

    private async void OnBackupClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        AppendLog("开始备份（同一存档会覆盖上一次备份）…");

        try
        {
            var summary = await Task.Run(() => _service.Create(_profile, AppendLog));
            AppendLog($"备份完成：{summary.Manifest.FileCount} 个文件，{summary.Manifest.TotalBytes / 1024.0 / 1024:0.0} MB");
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
            "恢复前会自动保存当前状态快照；恢复后请先断网启动游戏确认，再联网。\n\n确定继续？",
            "恢复存档", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);

        if (confirm != MessageBoxResult.Yes) return;

        SetBusy(true);
        try
        {
            var result = await Task.Run(() => _service.Restore(_profile, AppendLog));
            AppendLog($"恢复完成：写入 {result.Copied}，删除 {result.Deleted}，校验 {result.Verified}");
            AppendLog("恢复前快照：" + result.PreRestoreDirectory);
            RefreshState();
            MessageBox.Show(this, "恢复完成。建议先断网启动游戏确认存档正常，再联网同步。", "恢复",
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

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        var dir = _service.DirectoryFor(_profile.Key);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BackupButton.IsEnabled = !busy;
        VerifyButton.IsEnabled = !busy;
        RestoreButton.IsEnabled = !busy;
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
