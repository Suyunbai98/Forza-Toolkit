using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Updates;

namespace FH6Manager.App.Services;

public enum UpdateUiPhase
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    ReadyToRestart,
    ManualDownloadRequired,
    Error,
}

/// <summary>
/// 桌面端在线检查更新与无锁热更新协调器。
/// 严格纯便携：暂存/更新器/日志均位于软件根目录，无写权限直接报错不回退 C 盘、不弹 UAC。
/// </summary>
public sealed class UpdateCoordinator : INotifyPropertyChanged, IDisposable
{
    private readonly UpdateCheckService _checkService;
    private readonly UpdateDownloadService _downloadService;
    private readonly Func<string> _resolveAppRoot;
    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _autoCheckCts;
    private ReleaseInfo? _availableRelease;
    private string? _effectiveStagedDir;
    private string? _manualDownloadUrl;
    private UpdateUiPhase _phase = UpdateUiPhase.Idle;
    private string _statusText = string.Empty;
    private string _releaseNotes = string.Empty;
    private string _sourceBadge = string.Empty;
    private double _downloadPercent;
    private string _downloadDetail = string.Empty;
    private bool _hasAvailableUpdate;
    private string _availableVersionText = string.Empty;
    private int _checkInFlight;
    private int _stateEpoch;
    private volatile bool _disposed;

    public UpdateCoordinator(
        UpdateCheckService? checkService = null,
        UpdateDownloadService? downloadService = null,
        Func<string>? resolveAppRoot = null)
    {
        var current = AppVersion.GetCurrentVersion(typeof(UpdateCoordinator).Assembly);
        CurrentVersion = current;
        _checkService = checkService ?? new UpdateCheckService(
            [new GitHubReleaseProvider(clientVersion: current), new GiteeReleaseProvider(clientVersion: current)],
            new UpdateCacheStore());
        _downloadService = downloadService ?? new UpdateDownloadService(
            fallbackProvider: new GiteeReleaseProvider(clientVersion: current),
            clientVersion: current);
        _resolveAppRoot = resolveAppRoot ?? (() => CarCatalog.ResolveAppRoot());
    }

    public AppVersion CurrentVersion { get; }

    public UpdateUiPhase Phase
    {
        get => _phase;
        private set
        {
            if (_phase == value) return;
            _phase = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsPanelVisible));
            OnPropertyChanged(nameof(IsChecking));
            OnPropertyChanged(nameof(IsDownloading));
            OnPropertyChanged(nameof(CanCheckNow));
            OnPropertyChanged(nameof(CanDownload));
            OnPropertyChanged(nameof(CanSkip));
            OnPropertyChanged(nameof(CanRestartApply));
            OnPropertyChanged(nameof(CanManualDownload));
        }
    }

    public bool HasAvailableUpdate
    {
        get => _hasAvailableUpdate;
        private set
        {
            if (_hasAvailableUpdate == value) return;
            _hasAvailableUpdate = value;
            OnPropertyChanged();
        }
    }

    public string AvailableVersionText
    {
        get => _availableVersionText;
        private set => Set(ref _availableVersionText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    public string ReleaseNotes
    {
        get => _releaseNotes;
        private set => Set(ref _releaseNotes, value);
    }

    public string SourceBadge
    {
        get => _sourceBadge;
        private set => Set(ref _sourceBadge, value);
    }

    public double DownloadPercent
    {
        get => _downloadPercent;
        private set => Set(ref _downloadPercent, value);
    }

    public string DownloadDetail
    {
        get => _downloadDetail;
        private set => Set(ref _downloadDetail, value);
    }

    public bool IsPanelVisible => Phase is
        UpdateUiPhase.UpdateAvailable or
        UpdateUiPhase.Downloading or
        UpdateUiPhase.ReadyToRestart or
        UpdateUiPhase.ManualDownloadRequired or
        UpdateUiPhase.Error;

    public bool IsChecking => Phase == UpdateUiPhase.Checking;
    public bool IsDownloading => Phase == UpdateUiPhase.Downloading;
    public bool CanCheckNow => Phase is not (UpdateUiPhase.Checking or UpdateUiPhase.Downloading);
    public bool CanDownload => Phase == UpdateUiPhase.UpdateAvailable && _availableRelease?.PackageAsset is not null;
    public bool CanSkip => Phase == UpdateUiPhase.UpdateAvailable && _availableRelease is not null;
    public bool CanRestartApply => Phase == UpdateUiPhase.ReadyToRestart && !string.IsNullOrWhiteSpace(_effectiveStagedDir);
    public bool CanManualDownload => !string.IsNullOrWhiteSpace(_manualDownloadUrl);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void CleanupPreviousArtifactsAsync()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(1500).ConfigureAwait(false);
            if (_disposed || Phase is UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart)
                return;
            try { UpdateHandoffBuilder.CleanupUpdateArtifacts(_resolveAppRoot()); }
            catch (Exception) { /* 静默 */ }
        });
    }

    public void NotifyUpdatedTo(string rawVersion)
    {
        if (AppVersion.TryParse(rawVersion, out var v))
            StatusText = $"已更新至 {v.ToDisplayString()}";
        else if (!string.IsNullOrWhiteSpace(rawVersion))
            StatusText = $"已更新至 {rawVersion}";
    }

    public void ScheduleStartupAutoCheck()
    {
        if (_disposed || !SettingsStore.Current.Update.AutoCheckUpdates) return;

        var prev = Interlocked.Exchange(ref _autoCheckCts, null);
        try { prev?.Cancel(); } catch { /* 忽略 */ }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _autoCheckCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3500, token).ConfigureAwait(false);
                if (_disposed || token.IsCancellationRequested) return;
                if (!SettingsStore.Current.Update.AutoCheckUpdates) return;
                await CheckForUpdatesAsync(manual: false, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 窗口关闭
            }
            catch (ObjectDisposedException)
            {
                // 已释放
            }
            catch (Exception ex)
            {
                LogUpdateDiagnostic($"Auto check failed: {ex.Message}");
            }
            finally
            {
                Interlocked.CompareExchange(ref _autoCheckCts, null, cts);
                try { cts.Dispose(); } catch { /* 忽略 */ }
            }
        });
    }

    public async Task CheckForUpdatesAsync(bool manual, CancellationToken cancellationToken = default)
    {
        if (_disposed || Phase is UpdateUiPhase.Checking or UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart)
            return;
        if (Interlocked.CompareExchange(ref _checkInFlight, 1, 0) != 0)
            return;

        var startEpoch = Volatile.Read(ref _stateEpoch);
        if (manual)
        {
            RunOnUi(() =>
            {
                if (_disposed || Phase is UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart) return;
                Phase = UpdateUiPhase.Checking;
                StatusText = "正在检查更新…";
            });
        }

        try
        {
            var opts = new UpdateCheckOptions(
                Force: manual,
                SkippedVersion: SettingsStore.Current.Update.SkippedUpdateVersion);

            var result = await _checkService.CheckAsync(CurrentVersion, opts, cancellationToken).ConfigureAwait(false);

            RunOnUi(() => ApplyCheckResult(result, manual, startEpoch));
        }
        catch (OperationCanceledException)
        {
            if (manual)
            {
                RunOnUi(() =>
                {
                    if (_disposed || Phase is UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart) return;
                    Phase = UpdateUiPhase.Idle;
                    StatusText = string.Empty;
                });
            }
        }
        catch (Exception ex)
        {
            LogUpdateDiagnostic($"Check error: {ex.Message}");
            if (manual)
            {
                RunOnUi(() =>
                {
                    if (_disposed || Phase is UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart) return;
                    AvailableVersionText = string.Empty;
                    ReleaseNotes = string.Empty;
                    SourceBadge = string.Empty;
                    DownloadDetail = ex.Message;
                    Phase = UpdateUiPhase.Error;
                    StatusText = $"检查失败：{ex.Message}";
                });
            }
        }
        finally
        {
            Interlocked.Exchange(ref _checkInFlight, 0);
        }
    }

    private void ApplyCheckResult(UpdateCheckResult result, bool manual, int startEpoch)
    {
        if (_disposed ||
            Phase is UpdateUiPhase.Downloading or UpdateUiPhase.ReadyToRestart ||
            Volatile.Read(ref _stateEpoch) != startEpoch)
        {
            return;
        }

        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable when result.Release is { } release:
                _availableRelease = release;
                _effectiveStagedDir = null;
                _manualDownloadUrl = UpdateHandoffBuilder.IsAllowedExternalUrl(release.HtmlUrl, out var safe)
                    ? safe!.AbsoluteUri
                    : null;
                AvailableVersionText = release.Version.ToDisplayString();
                SourceBadge = release.Source == ReleaseSource.GitHub ? "GitHub" : "Gitee";
                ReleaseNotes = TrimNotes(release.Body);
                DownloadDetail = string.Empty;
                HasAvailableUpdate = true;
                StatusText = $"发现新版本 {release.Version.ToDisplayString()}";
                Phase = UpdateUiPhase.UpdateAvailable;
                OnPropertyChanged(nameof(CanManualDownload));
                break;

            case UpdateCheckStatus.UpToDate:
                _availableRelease = null;
                _effectiveStagedDir = null;
                HasAvailableUpdate = false;
                if (manual)
                {
                    AvailableVersionText = string.Empty;
                    ReleaseNotes = string.Empty;
                    SourceBadge = string.Empty;
                    DownloadDetail = string.Empty;
                    Phase = UpdateUiPhase.UpToDate;
                    StatusText = result.FromCache ? "已是最新版本（缓存）" : "已是最新版本";
                }
                else if (Phase == UpdateUiPhase.Idle)
                {
                    StatusText = string.Empty;
                }
                break;

            case UpdateCheckStatus.RateLimited:
                LogUpdateDiagnostic($"Update check rate limited: {result.Error}");
                if (manual)
                {
                    _availableRelease = null;
                    _effectiveStagedDir = null;
                    AvailableVersionText = string.Empty;
                    ReleaseNotes = string.Empty;
                    SourceBadge = string.Empty;
                    DownloadDetail = string.IsNullOrWhiteSpace(result.Error) ? "接口触发限流，请稍后再试" : result.Error;
                    Phase = UpdateUiPhase.Error;
                    StatusText = "接口触发限流，请稍后再试";
                }
                break;

            default:
                LogUpdateDiagnostic($"Update check failed: {result.Error}");
                if (manual)
                {
                    _availableRelease = null;
                    _effectiveStagedDir = null;
                    AvailableVersionText = string.Empty;
                    ReleaseNotes = string.Empty;
                    SourceBadge = string.Empty;
                    DownloadDetail = string.IsNullOrWhiteSpace(result.Error) ? "检查更新失败" : result.Error;
                    Phase = UpdateUiPhase.Error;
                    StatusText = string.IsNullOrWhiteSpace(result.Error) ? "检查更新失败" : $"检查失败：{result.Error}";
                }
                break;
        }
    }

    public async Task DownloadUpdateAsync()
    {
        if (_disposed || _availableRelease is not { } release || Phase == UpdateUiPhase.Downloading)
            return;

        Interlocked.Increment(ref _stateEpoch);
        var appRoot = _resolveAppRoot();

        var prev = Interlocked.Exchange(ref _downloadCts, null);
        try { prev?.Cancel(); } catch { /* 忽略 */ }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _downloadCts = cts;

        Phase = UpdateUiPhase.Downloading;
        DownloadPercent = 0;
        DownloadDetail = "正在获取校验清单…";
        StatusText = $"正在下载 {release.Version.ToDisplayString()}…";

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            RunOnUi(() =>
            {
                if (_disposed || Phase != UpdateUiPhase.Downloading) return;
                SourceBadge = p.Source == ReleaseSource.GitHub ? "GitHub" : "Gitee";
                if (p.TotalBytes is > 0)
                {
                    DownloadPercent = Math.Clamp(p.BytesDownloaded * 100.0 / p.TotalBytes.Value, 0, 100);
                    DownloadDetail = $"{FormatMb(p.BytesDownloaded)} / {FormatMb(p.TotalBytes.Value)} · {FormatSpeed(p.BytesPerSecond)}";
                }
                else if (p.BytesDownloaded > 0)
                {
                    DownloadDetail = $"{FormatMb(p.BytesDownloaded)} · {FormatSpeed(p.BytesPerSecond)}";
                }
                else
                {
                    DownloadDetail = p.Stage;
                }
            });
        });

        UpdateDownloadResult result;
        try
        {
            result = await Task.Run(
                () => _downloadService.DownloadAndStageAsync(release, appRoot, progress, token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            result = new UpdateDownloadResult(
                UpdateDownloadStatus.Cancelled,
                null, null, null, null, release.Source,
                _manualDownloadUrl,
                "已取消下载更新。");
        }
        catch (ObjectDisposedException)
        {
            result = new UpdateDownloadResult(
                UpdateDownloadStatus.Cancelled,
                null, null, null, null, release.Source,
                _manualDownloadUrl,
                "下载已取消。");
        }
        catch (Exception ex)
        {
            LogUpdateDiagnostic($"Download error: {ex.Message}");
            result = new UpdateDownloadResult(
                UpdateDownloadStatus.Failed,
                null, null, null, null, release.Source,
                _manualDownloadUrl,
                $"更新下载失败：{ex.Message}");
        }
        finally
        {
            Interlocked.CompareExchange(ref _downloadCts, null, cts);
            try { cts.Dispose(); } catch { /* 忽略 */ }
        }

        if (_disposed) return;

        RunOnUi(() =>
        {
            if (_disposed) return;

            if (result.Source is { } src)
                SourceBadge = src == ReleaseSource.GitHub ? "GitHub" : "Gitee";

            if (!string.IsNullOrWhiteSpace(result.ManualDownloadUrl))
                _manualDownloadUrl = result.ManualDownloadUrl;
            OnPropertyChanged(nameof(CanManualDownload));

            switch (result.Status)
            {
                case UpdateDownloadStatus.Ready:
                    Interlocked.Increment(ref _stateEpoch);
                    _effectiveStagedDir = result.EffectiveRootDirectory;
                    DownloadPercent = 100;
                    DownloadDetail = "SHA-256 校验通过，已就绪";
                    StatusText = $"{release.Version.ToDisplayString()} 已下载完成，等待重启更新";
                    Phase = UpdateUiPhase.ReadyToRestart;
                    break;

                case UpdateDownloadStatus.ManualDownloadRequired:
                    DownloadDetail = result.Error ?? "请前往浏览器手动下载";
                    StatusText = "需前往浏览器手动下载";
                    Phase = UpdateUiPhase.ManualDownloadRequired;
                    break;

                case UpdateDownloadStatus.Cancelled:
                    DownloadDetail = string.Empty;
                    StatusText = $"发现新版本 {release.Version.ToDisplayString()}";
                    Phase = UpdateUiPhase.UpdateAvailable;
                    break;

                case UpdateDownloadStatus.AccessDenied:
                    DownloadDetail = result.Error ?? "软件目录无写入权限，更新失败";
                    StatusText = "无写入权限，更新失败";
                    Phase = UpdateUiPhase.Error;
                    break;

                default:
                    DownloadDetail = result.Error ?? "下载或校验失败";
                    StatusText = "更新下载失败";
                    Phase = UpdateUiPhase.Error;
                    break;
            }
        });
    }

    public void CancelDownload()
    {
        try { _downloadCts?.Cancel(); } catch { /* 忽略 */ }
    }

    public void SkipCurrentUpdate()
    {
        if (_availableRelease is not { } release) return;

        SettingsStore.Current.Update.SkippedUpdateVersion = release.Version.ToString();
        SettingsStore.Save();
        HasAvailableUpdate = false;
        _availableRelease = null;
        _effectiveStagedDir = null;
        Phase = UpdateUiPhase.Idle;
        StatusText = $"已跳过 {release.Version.ToDisplayString()}";
    }

    public bool TryRestartAndApplyUpdate(Func<string?> getBusyReason, out string? error)
    {
        error = null;
        if (_availableRelease is not { } release || string.IsNullOrWhiteSpace(_effectiveStagedDir))
        {
            error = "没有已就绪的更新包。";
            return false;
        }

        var busyReason = getBusyReason();
        if (!string.IsNullOrWhiteSpace(busyReason))
        {
            error = $"当前正在{busyReason}，请等待完成后再重启更新。";
            return false;
        }

        var appRoot = _resolveAppRoot();
        if (!UpdateHandoffBuilder.IsPortableInstall(appRoot))
        {
            error = "当前运行环境不是标准便携发行包结构（缺少根目录启动器），无法原地热更新；请前往浏览器手动下载。";
            return false;
        }

        if (!UpdateHandoffBuilder.CanWriteToDirectory(appRoot))
        {
            error = $"软件目录无写入权限，更新失败（{appRoot}）。";
            Phase = UpdateUiPhase.Error;
            StatusText = "无写入权限，更新失败";
            DownloadDetail = error;
            return false;
        }

        try
        {
            using var proc = Process.GetCurrentProcess();
            var startUtc = new DateTimeOffset(proc.StartTime.ToUniversalTime());
            var plan = UpdateHandoffBuilder.PrepareHandoff(appRoot, _effectiveStagedDir, release.Version, proc.Id, startUtc);

            var psi = new ProcessStartInfo(plan.UpdaterExecutablePath)
            {
                WorkingDirectory = Path.GetDirectoryName(plan.UpdaterExecutablePath)!,
                UseShellExecute = false,
            };
            foreach (var arg in plan.ArgumentList)
                psi.ArgumentList.Add(arg);

            using var _ = Process.Start(psi);
            Application.Current?.Shutdown();
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            error = $"软件目录无写入权限，更新失败：{ex.Message}";
            Phase = UpdateUiPhase.Error;
            StatusText = "无写入权限，更新失败";
            DownloadDetail = error;
            return false;
        }
        catch (Exception ex)
        {
            error = $"启动更新器失败：{ex.Message}";
            Phase = UpdateUiPhase.Error;
            StatusText = "启动更新器失败";
            DownloadDetail = error;
            return false;
        }
    }

    public void OpenManualDownload()
    {
        if (!UpdateHandoffBuilder.IsAllowedExternalUrl(_manualDownloadUrl, out var safeUri))
            return;

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(safeUri!.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogUpdateDiagnostic($"Open browser failed: {ex.Message}");
        }
    }

    private void LogUpdateDiagnostic(string message)
    {
        StartupDiagnostics.Mark("Update", message);
        try
        {
            var path = Path.Combine(_resolveAppRoot(), "logs", "update.log");
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch (Exception) { /* 只读目录静默忽略 */ }
    }

    private static string TrimNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "（此版本未附带更新说明）";
        var normalized = body.Replace("\r\n", "\n").Trim();
        return normalized.Length <= 1500 ? normalized : normalized[..1500] + "\n…";
    }

    private static string FormatMb(long bytes) => $"{bytes / 1024.0 / 1024.0:0.0} MB";

    private static string FormatSpeed(double bytesPerSec) =>
        bytesPerSec >= 1024 * 1024
            ? $"{bytesPerSec / 1024.0 / 1024.0:0.0} MB/s"
            : $"{bytesPerSec / 1024.0:0} KB/s";

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        _disposed = true;
        // 仅发送取消信号，CTS 由各自任务 finally 块安全 Dispose，消除跨线程 ObjectDisposedException 竞态
        try { Volatile.Read(ref _autoCheckCts)?.Cancel(); } catch { /* 忽略 */ }
        try { Volatile.Read(ref _downloadCts)?.Cancel(); } catch { /* 忽略 */ }
    }
}
