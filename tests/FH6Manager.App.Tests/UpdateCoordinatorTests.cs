using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using FH6Manager.App.Services;
using FH6Manager.Core.Updates;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class UpdateCoordinatorTests : IDisposable
{
    private readonly string _appRoot = Path.Combine(Path.GetTempPath(), "fh6_updcoord_" + Guid.NewGuid().ToString("N"));

    public UpdateCoordinatorTests() => Directory.CreateDirectory(_appRoot);

    public void Dispose()
    {
        try { Directory.Delete(_appRoot, recursive: true); } catch { /* 忽略 */ }
    }

    private sealed class BlockingProvider(Func<CancellationToken, Task<ProviderFetchOutcome>> handler) : IReleaseProvider
    {
        public ReleaseSource Source => ReleaseSource.GitHub;
        public Task<ProviderFetchOutcome> FetchLatestAsync(string? etag, CancellationToken cancellationToken = default) =>
            handler(cancellationToken);
    }

    private sealed class BlockingHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private static ReleaseInfo MakeFutureRelease() => new(
        "v9.9.9",
        AppVersion.Parse("9.9.9"),
        "v9.9.9",
        "release notes",
        "https://github.com/Suyunbai98/Forza-Toolkit/releases/tag/v9.9.9",
        DateTimeOffset.UtcNow,
        false,
        ReleaseSource.GitHub,
        new ReleaseAsset("Forza-Toolkit-v9.9.9-win-x64.zip", "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v9.9.9/Forza-Toolkit-v9.9.9-win-x64.zip", 1024),
        new ReleaseAsset("SHA256SUMS.txt", "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v9.9.9/SHA256SUMS.txt", 128));

    [Fact]
    public async Task DisposeDuringDownloadStartDoesNotThrowObjectDisposedException()
    {
        var release = MakeFutureRelease();
        var provider = new BlockingProvider(_ => Task.FromResult(new ProviderFetchOutcome(ProviderFetchStatus.Ok, ReleaseSource.GitHub, release)));
        var checkService = new UpdateCheckService([provider], new UpdateCacheStore(Path.Combine(_appRoot, "cache", "update-cache.json")));

        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var http = new HttpClient(new BlockingHttpHandler(async (_, ct) =>
        {
            requestStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        var downloadService = new UpdateDownloadService(http);
        using var coordinator = new UpdateCoordinator(checkService, downloadService, () => _appRoot);

        await coordinator.CheckForUpdatesAsync(manual: true);
        Assert.Equal(UpdateUiPhase.UpdateAvailable, coordinator.Phase);

        var downloadTask = coordinator.DownloadUpdateAsync();
        await requestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 模拟下载进行中立即关闭主窗口释放 UpdateCoordinator：绝不能抛 ObjectDisposedException
        coordinator.Dispose();
        await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task SlowBackgroundCheckDoesNotOverwriteDownloadingState()
    {
        var release = MakeFutureRelease();
        var allowSlowCheckToReturn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;

        var provider = new BlockingProvider(async ct =>
        {
            if (Interlocked.Increment(ref callCount) == 1)
                return new ProviderFetchOutcome(ProviderFetchStatus.Ok, ReleaseSource.GitHub, release);

            await allowSlowCheckToReturn.Task.WaitAsync(ct);
            return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, ReleaseSource.GitHub, Error: "late network timeout");
        });

        var checkService = new UpdateCheckService([provider], new UpdateCacheStore(Path.Combine(_appRoot, "cache", "update-cache.json")));
        var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDownload = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var http = new HttpClient(new BlockingHttpHandler(async (_, ct) =>
        {
            downloadStarted.TrySetResult();
            await releaseDownload.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        using var coordinator = new UpdateCoordinator(checkService, new UpdateDownloadService(http), () => _appRoot);

        // 第 1 次检查发现新版本
        await coordinator.CheckForUpdatesAsync(manual: true);
        Assert.Equal(UpdateUiPhase.UpdateAvailable, coordinator.Phase);

        // 启动第 2 次慢速检查，但立刻启动下载
        var slowCheckTask = coordinator.CheckForUpdatesAsync(manual: false);
        var downloadTask = coordinator.DownloadUpdateAsync();
        await downloadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateUiPhase.Downloading, coordinator.Phase);

        // 让慢检查返回，不应覆盖当前 Downloading 状态
        allowSlowCheckToReturn.TrySetResult();
        await slowCheckTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateUiPhase.Downloading, coordinator.Phase);

        coordinator.CancelDownload();
        releaseDownload.TrySetResult();
        await downloadTask.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
