using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FH6Manager.Core.Updates;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class UpdateDownloadServiceTests : IDisposable
{
    private readonly string _appRoot = Path.Combine(Path.GetTempPath(), "fh6_upd_dl_" + Guid.NewGuid().ToString("N"));

    public UpdateDownloadServiceTests() => Directory.CreateDirectory(_appRoot);

    public void Dispose()
    {
        try { Directory.Delete(_appRoot, recursive: true); } catch { /* 忽略 */ }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    private sealed class StallingStream : Stream
    {
        private readonly byte[] _prefix;
        private bool _sentPrefix;

        public StallingStream(byte[] prefix) => _prefix = prefix;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentPrefix)
            {
                _sentPrefix = true;
                _prefix.CopyTo(buffer);
                return _prefix.Length;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StubFallbackProvider(ReleaseInfo? release) : IReleaseProvider
    {
        public ReleaseSource Source => ReleaseSource.Gitee;

        public Task<ProviderFetchOutcome> FetchLatestAsync(string? etag, CancellationToken cancellationToken = default) =>
            Task.FromResult(release is not null
                ? new ProviderFetchOutcome(ProviderFetchStatus.Ok, Source, release)
                : new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "none"));
    }

    private static byte[] BuildValidPackageZip(string topFolder = "Forza-Toolkit-v1.1.0")
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var e1 = zip.CreateEntry($"{topFolder}/启动 FH6 工具箱.exe");
            using (var s = e1.Open()) s.Write("launcher-new"u8);

            var e2 = zip.CreateEntry($"{topFolder}/程序/FH6Manager.exe");
            using (var s = e2.Open()) s.Write("app-new"u8);
        }
        return ms.ToArray();
    }

    private static byte[] BuildZipSlipPackage()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var bad = zip.CreateEntry("../evil.txt");
            using (var s = bad.Open()) s.Write("boom"u8);
        }
        return ms.ToArray();
    }

    private static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static ReleaseInfo MakeRelease(
        ReleaseSource source,
        string pkgUrl,
        string? sumsUrl,
        string pkgName = "Forza-Toolkit-v1.1.0-win-x64.zip") =>
        new(
            "v1.1.0",
            AppVersion.Parse("1.1.0"),
            "V1.1.0",
            "Notes",
            source == ReleaseSource.GitHub
                ? "https://github.com/Suyunbai98/Forza-Toolkit/releases/tag/v1.1.0"
                : "https://gitee.com/suyunbai/Forza-Toolkit/releases/tag/v1.1.0",
            DateTimeOffset.UtcNow,
            false,
            source,
            new ReleaseAsset(pkgName, pkgUrl, 1024),
            sumsUrl is null ? null : new ReleaseAsset("SHA256SUMS.txt", sumsUrl, 128));

    [Fact]
    public async Task GitHubDownloadVerifiesShaAndUnwrapsTopFolder()
    {
        var zip = BuildValidPackageZip();
        var hash = Sha256Hex(zip);
        var sums = $"{hash}  Forza-Toolkit-v1.1.0-win-x64.zip\n";

        var http = new HttpClient(new StubHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zip),
            });
        }));

        var release = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/Forza-Toolkit-v1.1.0-win-x64.zip",
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");

        var service = new UpdateDownloadService(http);
        var result = await service.DownloadAndStageAsync(release, _appRoot);

        Assert.Equal(UpdateDownloadStatus.Ready, result.Status);
        Assert.Equal(ReleaseSource.GitHub, result.Source);
        Assert.NotNull(result.EffectiveRootDirectory);
        Assert.True(File.Exists(Path.Combine(result.EffectiveRootDirectory!, "程序", "FH6Manager.exe")));
        Assert.StartsWith(UpdateHandoffBuilder.GetUpdateRoot(_appRoot), result.StagedDirectory!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GitHubStallSwitchesToGiteeFallback()
    {
        var zip = BuildValidPackageZip();
        var hash = Sha256Hex(zip);
        var sums = $"{hash}  Forza-Toolkit-v1.1.0-win-x64.zip\n";

        var http = new HttpClient(new StubHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                });

            if (url.Contains("github.com"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StallingStream([0x50, 0x4B, 0x03, 0x04])),
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zip),
            });
        }));

        var gh = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");
        var gt = MakeRelease(
            ReleaseSource.Gitee,
            "https://gitee.com/suyunbai/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://gitee.com/suyunbai/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");

        var service = new UpdateDownloadService(http, new StubFallbackProvider(gt), stallTimeout: TimeSpan.FromMilliseconds(150));
        var result = await service.DownloadAndStageAsync(gh, _appRoot);

        Assert.Equal(UpdateDownloadStatus.Ready, result.Status);
        Assert.Equal(ReleaseSource.Gitee, result.Source);
    }

    [Fact]
    public async Task GiteeHtmlLoginWallReturnsManualDownloadRequired()
    {
        var zip = BuildValidPackageZip();
        var hash = Sha256Hex(zip);
        var sums = $"{hash}  Forza-Toolkit-v1.1.0-win-x64.zip\n";

        var http = new HttpClient(new StubHandler((req, _) =>
        {
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("github.com") && url.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                });
            if (url.Contains("github.com"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>Please login</body></html>", Encoding.UTF8, "text/html"),
            });
        }));

        var gh = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");
        var gt = MakeRelease(
            ReleaseSource.Gitee,
            "https://gitee.com/suyunbai/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://gitee.com/suyunbai/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");

        var service = new UpdateDownloadService(http, new StubFallbackProvider(gt));
        var result = await service.DownloadAndStageAsync(gh, _appRoot);

        Assert.Equal(UpdateDownloadStatus.ManualDownloadRequired, result.Status);
        Assert.NotNull(result.ManualDownloadUrl);
    }

    [Fact]
    public async Task ShaMismatchDeletesTempFileAndFails()
    {
        var zip = BuildValidPackageZip();
        var wrongSums = new string('0', 64) + "  Forza-Toolkit-v1.1.0-win-x64.zip\n";

        var http = new HttpClient(new StubHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(wrongSums, Encoding.UTF8, "text/plain"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zip),
            });
        }));

        var gh = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");

        var service = new UpdateDownloadService(http);
        var result = await service.DownloadAndStageAsync(gh, _appRoot);

        Assert.Equal(UpdateDownloadStatus.VerificationFailed, result.Status);
        var tmpFile = Path.Combine(UpdateHandoffBuilder.GetUpdateRoot(_appRoot), "v1.1.0", "package.zip.tmp");
        Assert.False(File.Exists(tmpFile));
    }

    [Fact]
    public async Task MissingChecksumsRefusesAutoUpdate()
    {
        var gh = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            sumsUrl: null);

        var service = new UpdateDownloadService(new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)))));
        var result = await service.DownloadAndStageAsync(gh, _appRoot);

        Assert.Equal(UpdateDownloadStatus.VerificationFailed, result.Status);
    }

    [Fact]
    public async Task ZipSlipPackageIsRejected()
    {
        var badZip = BuildZipSlipPackage();
        var sums = $"{Sha256Hex(badZip)}  Forza-Toolkit-v1.1.0-win-x64.zip\n";

        var http = new HttpClient(new StubHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.EndsWith("SHA256SUMS.txt"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(sums, Encoding.UTF8, "text/plain"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(badZip),
            });
        }));

        var gh = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");

        var service = new UpdateDownloadService(http);
        var result = await service.DownloadAndStageAsync(gh, _appRoot);

        Assert.Equal(UpdateDownloadStatus.VerificationFailed, result.Status);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_appRoot)!, "evil.txt")));
    }

    [Theory]
    [InlineData("https://github.com/Suyunbai98/Forza-Toolkit/releases/tag/v1.1.0", true)]
    [InlineData("https://gitee.com/suyunbai/Forza-Toolkit/releases/tag/v1.1.0", true)]
    [InlineData("http://github.com/Suyunbai98/Forza-Toolkit/releases/tag/v1.1.0", false)]
    [InlineData("https://evil-github.com/Suyunbai98/Forza-Toolkit/releases/tag/v1.1.0", false)]
    [InlineData("https://github.com/other/repo/releases/tag/v1.1.0", false)]
    [InlineData("https://user:pass@github.com/Suyunbai98/Forza-Toolkit/releases", false)]
    [InlineData("https://github.com/Suyunbai98/Forza-Toolkit-evil/releases", false)]
    [InlineData("https://github.com/Suyunbai98/Forza-Toolkit/../other/releases", false)]
    [InlineData("https://github.com/Suyunbai98/Forza-Toolkit/%2e%2e/other", false)]
    public void ExternalUrlWhitelistChecksHostAndScheme(string url, bool expected)
    {
        Assert.Equal(expected, UpdateHandoffBuilder.IsAllowedExternalUrl(url, out _));
    }

    [Theory]
    [InlineData("https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/123/pkg.zip", true)]
    [InlineData("https://release-assets.githubusercontent.com/123/pkg.zip", true)]
    [InlineData("https://gitee.com/suyunbai/Forza-Toolkit/releases/download/v1.1.0/pkg.zip", true)]
    [InlineData("http://objects.githubusercontent.com/123/pkg.zip", false)]
    [InlineData("https://127.0.0.1/pkg.zip", false)]
    [InlineData("https://evil.example.com/pkg.zip", false)]
    [InlineData("https://github.com/Suyunbai98/Forza-Toolkit-fake/pkg.zip", false)]
    public void DownloadUrlWhitelistValidatesHostSchemeAndPrefix(string url, bool expected)
    {
        Assert.Equal(expected, UpdateHandoffBuilder.IsAllowedDownloadUrl(url, out _));
    }

    [Fact]
    public async Task RedirectDowngradeToHttpOrUntrustedHostIsRejectedBeforeSending()
    {
        var requestedUrls = new List<string>();
        var http = new HttpClient(new StubHandler((req, _) =>
        {
            requestedUrls.Add(req.RequestUri!.AbsoluteUri);
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("http://objects.githubusercontent.com/downgraded.txt");
            return Task.FromResult(redirect);
        }));

        var gh = MakeRelease(
            ReleaseSource.GitHub,
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/pkg.zip",
            "https://github.com/Suyunbai98/Forza-Toolkit/releases/download/v1.1.0/SHA256SUMS.txt");

        var service = new UpdateDownloadService(http);
        var result = await service.DownloadAndStageAsync(gh, _appRoot);

        Assert.Equal(UpdateDownloadStatus.VerificationFailed, result.Status);
        Assert.DoesNotContain(requestedUrls, u => u.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExtractZipSafelyRestoresEntryTimestamps()
    {
        var zipPath = Path.Combine(_appRoot, "stamped.zip");
        var extractDir = Path.Combine(_appRoot, "extracted");
        // ZIP DOS 时间戳无时区字段，.NET ZipArchive 按本地时间读写
        var expectedLocal = new DateTime(2025, 6, 15, 10, 30, 0, DateTimeKind.Local);
        var expectedUtc = expectedLocal.ToUniversalTime();

        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("Forza-Toolkit/数据/cars-gitee.json");
            entry.LastWriteTime = new DateTimeOffset(expectedLocal);
            using var w = new StreamWriter(entry.Open());
            w.Write("{\"fh6\":{}}");
        }

        UpdateDownloadService.ExtractZipSafely(zipPath, extractDir);

        var outFile = Path.Combine(extractDir, "Forza-Toolkit", "数据", "cars-gitee.json");
        Assert.True(File.Exists(outFile));
        var actualUtc = File.GetLastWriteTimeUtc(outFile);
        Assert.True(Math.Abs((actualUtc - expectedUtc).TotalSeconds) <= 2, $"Expected {expectedUtc:O}, got {actualUtc:O}");
    }
}
