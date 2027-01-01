using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using FH6Manager.Core.Updates;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class UpdateCheckServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "fh6_upd_chk_" + Guid.NewGuid().ToString("N"));
    private readonly string _cachePath;

    public UpdateCheckServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _cachePath = Path.Combine(_tempDir, "update-cache.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* 忽略 */ }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private static string GitHubJson(string tag = "v1.1.0", string pkgName = "Forza-Toolkit-v1.1.0-win-x64.zip", string body = "Notes") =>
        $$"""
        {
          "tag_name": "{{tag}}",
          "name": "Forza Toolkit {{tag}}",
          "body": "{{body}}",
          "html_url": "https://github.com/Suyunbai98/Forza-Toolkit/releases/tag/{{tag}}",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-30T10:00:00Z",
          "assets": [
            { "name": "Forza-Toolkit-source.zip", "browser_download_url": "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/{{tag}}/source.zip", "size": 100 },
            { "name": "{{pkgName}}", "browser_download_url": "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/{{tag}}/{{pkgName}}", "size": 2048 },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/{{tag}}/SHA256SUMS.txt", "size": 128 }
          ]
        }
        """;

    private static string GiteeJson(string tag = "v1.1.0", bool prerelease = false, bool includeHtmlUrl = false) =>
        $$"""
        {
          "tag_name": "{{tag}}",
          "name": "Gitee {{tag}}",
          "body": "Gitee notes",
          {{(includeHtmlUrl ? $"\"html_url\": \"https://gitee.com/suyunbai/Forza-Toolkit/releases/tag/{tag}\"," : "")}}
          "prerelease": {{(prerelease ? "true" : "false")}},
          "created_at": "2026-12-30T10:00:00Z",
          "assets": [
            { "name": "FH6工具箱-V1.1.0-win-x64.zip", "browser_download_url": "https://gitee.com/suyunbai/Forza-Toolkit/releases/download/{{tag}}/FH6.zip", "size": 2048 },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://gitee.com/suyunbai/Forza-Toolkit/releases/download/{{tag}}/SHA256SUMS.txt", "size": 128 }
          ]
        }
        """;

    [Fact]
    public async Task GitHubSuccessDoesNotCallGiteeAndExcludesSourceAsset()
    {
        var giteeCalls = 0;
        var ghHttp = new HttpClient(new StubHandler((req, _) =>
        {
            Assert.True(req.Headers.UserAgent.Count > 0);
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GitHubJson(), Encoding.UTF8, "application/json"),
            };
            resp.Headers.ETag = new EntityTagHeaderValue("\"gh-v1\"");
            return Task.FromResult(resp);
        }));
        var gtHttp = new HttpClient(new StubHandler((_, _) =>
        {
            giteeCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }));

        var service = new UpdateCheckService(
            [new GitHubReleaseProvider(ghHttp), new GiteeReleaseProvider(gtHttp)],
            new UpdateCacheStore(_cachePath));

        var result = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true));

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(ReleaseSource.GitHub, result.HitSource);
        Assert.Equal(0, giteeCalls);
        Assert.NotNull(result.Release?.PackageAsset);
        Assert.Equal("Forza-Toolkit-v1.1.0-win-x64.zip", result.Release!.PackageAsset!.Name);
        Assert.Equal("SHA256SUMS.txt", result.Release.ChecksumsAsset?.Name);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    public async Task GitHubFailureOrRateLimitFallsBackToGitee(HttpStatusCode status, bool setRateLimitZero)
    {
        var ghHttp = new HttpClient(new StubHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(status);
            if (setRateLimitZero) resp.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
            return Task.FromResult(resp);
        }));
        var gtHttp = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GiteeJson("v1.1.0", includeHtmlUrl: false), Encoding.UTF8, "application/json"),
            })));

        var service = new UpdateCheckService(
            [new GitHubReleaseProvider(ghHttp), new GiteeReleaseProvider(gtHttp)],
            new UpdateCacheStore(_cachePath));

        var result = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true));

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(ReleaseSource.Gitee, result.HitSource);
        Assert.Equal("https://gitee.com/suyunbai/Forza-Toolkit/releases/tag/v1.1.0", result.Release!.HtmlUrl);
        Assert.Equal("FH6工具箱-V1.1.0-win-x64.zip", result.Release.PackageAsset?.Name);
    }

    [Fact]
    public async Task GitHubTimeoutFallsBackToGitee()
    {
        var ghHttp = new HttpClient(new StubHandler(async (_, ct) =>
        {
            await Task.Delay(5000, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var gtHttp = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GiteeJson("v1.2.0", includeHtmlUrl: true), Encoding.UTF8, "application/json"),
            })));

        var service = new UpdateCheckService(
            [new GitHubReleaseProvider(ghHttp, timeout: TimeSpan.FromMilliseconds(80)), new GiteeReleaseProvider(gtHttp)],
            new UpdateCacheStore(_cachePath));

        var result = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(ReleaseSource.Gitee, result.HitSource);
        Assert.Equal(AppVersion.Parse("1.2.0"), result.Release!.Version);
    }

    [Fact]
    public async Task NotModifiedReusesCachedReleaseWithETag()
    {
        var call = 0;
        string? seenIfNoneMatch = null;
        var ghHttp = new HttpClient(new StubHandler((req, _) =>
        {
            call++;
            if (call == 1)
            {
                var r = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(GitHubJson("v1.1.0"), Encoding.UTF8, "application/json"),
                };
                r.Headers.ETag = new EntityTagHeaderValue("\"etag-123\"");
                return Task.FromResult(r);
            }

            seenIfNoneMatch = req.Headers.TryGetValues("If-None-Match", out var vals)
                ? string.Join(",", vals)
                : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        }));

        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var store = new UpdateCacheStore(_cachePath);
        var service = new UpdateCheckService([new GitHubReleaseProvider(ghHttp)], store, () => now);

        var first = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, first.Status);
        Assert.False(first.FromCache);

        // 强制检查携带 ETag 并命中 304
        var second = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true));
        Assert.Equal("\"etag-123\"", seenIfNoneMatch);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, second.Status);
        Assert.True(second.FromCache);
        Assert.Equal(AppVersion.Parse("1.1.0"), second.Release!.Version);
    }

    [Fact]
    public async Task CooldownAndSkippedVersionAreRespectedUnlessForced()
    {
        var requests = 0;
        var ghHttp = new HttpClient(new StubHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GitHubJson("v1.1.0"), Encoding.UTF8, "application/json"),
            });
        }));

        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var service = new UpdateCheckService(
            [new GitHubReleaseProvider(ghHttp)],
            new UpdateCacheStore(_cachePath),
            () => now);

        var r1 = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: false));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, r1.Status);
        Assert.Equal(1, requests);

        // 冷却期内自动检查不发请求
        now = now.AddHours(2);
        var r2 = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: false));
        Assert.True(r2.FromCache);
        Assert.Equal(1, requests);

        // 自动检查过滤已跳过版本
        var r3 = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: false, SkippedVersion: "1.1.0"));
        Assert.Equal(UpdateCheckStatus.UpToDate, r3.Status);
        Assert.True(r3.WasSkipped);
        Assert.Equal(1, requests);

        // 手动检查忽略冷却和跳过
        var r4 = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true, SkippedVersion: "1.1.0"));
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, r4.Status);
        Assert.False(r4.WasSkipped);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task GiteePreReleaseIsFilteredOut()
    {
        var gtHttp = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GiteeJson("v2.0.0-beta.1", prerelease: true), Encoding.UTF8, "application/json"),
            })));

        var service = new UpdateCheckService(
            [new GiteeReleaseProvider(gtHttp)],
            new UpdateCacheStore(_cachePath));

        var result = await service.CheckAsync(AppVersion.Parse("1.0.9"), new UpdateCheckOptions(Force: true));
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Null(result.Release);
    }

    [Fact]
    public async Task ClockRollbackDoesNotPermanentlyBlockAutoCheck()
    {
        var requests = 0;
        var ghHttp = new HttpClient(new StubHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GitHubJson("v1.1.1"), Encoding.UTF8, "application/json"),
            });
        }));

        var now = new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var service = new UpdateCheckService(
            [new GitHubReleaseProvider(ghHttp)],
            new UpdateCacheStore(_cachePath),
            () => now);

        await service.CheckAsync(AppVersion.Parse("1.1.0"), new UpdateCheckOptions(Force: false));
        Assert.Equal(1, requests);

        // 系统时钟回拨 2 小时：不应被判定仍在冷却期而永久跳过检查
        now = now.AddHours(-2);
        await service.CheckAsync(AppVersion.Parse("1.1.0"), new UpdateCheckOptions(Force: false));
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task TagWithPreReleaseSuffixFilteredEvenWhenFlagIsFalse()
    {
        var ghHttp = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(GitHubJson("v2.0.0-beta.1"), Encoding.UTF8, "application/json"),
            })));

        var service = new UpdateCheckService(
            [new GitHubReleaseProvider(ghHttp)],
            new UpdateCacheStore(_cachePath));

        var result = await service.CheckAsync(AppVersion.Parse("1.1.0"), new UpdateCheckOptions(Force: true));
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Null(result.Release);
    }
}
