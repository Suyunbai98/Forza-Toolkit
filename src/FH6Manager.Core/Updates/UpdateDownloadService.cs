using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using FH6Manager.Core.IO;

namespace FH6Manager.Core.Updates;

/// <summary>
/// 双源流式下载 + 停滞检测 + 三道强制校验 + 安全解压（防 Zip-Slip）。
/// 暂存目录严格位于 &lt;appRoot&gt;\.update\；无写权限直接返回 AccessDenied，绝不回退 C 盘。
/// </summary>
public sealed class UpdateDownloadService
{
    public const long MaxPackageBytes = 256L * 1024 * 1024;
    public const long MaxChecksumsBytes = 1024L * 1024;
    public const long MaxExtractedFileBytes = 128L * 1024 * 1024;
    public const long MaxExtractedTotalBytes = 512L * 1024 * 1024;
    public const int MaxExtractedEntries = 5000;
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxTotalDownloadDuration = TimeSpan.FromMinutes(10);

    private static readonly byte[] ZipMagic = [0x50, 0x4B, 0x03, 0x04];

    private readonly HttpClient _http;
    private readonly IReleaseProvider? _fallbackProvider;
    private readonly TimeSpan _stallTimeout;
    private readonly string _userAgent;

    public UpdateDownloadService(
        HttpClient? httpClient = null,
        IReleaseProvider? fallbackProvider = null,
        TimeSpan? stallTimeout = null,
        AppVersion? clientVersion = null)
    {
        _http = httpClient ?? SharedHttp.UpdateClient;
        _fallbackProvider = fallbackProvider;
        _stallTimeout = stallTimeout ?? DefaultStallTimeout;
        _userAgent = $"Forza-Toolkit/{clientVersion ?? AppVersion.GetCurrentVersion()}";
    }

    public async Task<UpdateDownloadResult> DownloadAndStageAsync(
        ReleaseInfo primaryRelease,
        string appRoot,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(primaryRelease);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appRoot));
        var safeManualUrl = GetSafeManualUrl(primaryRelease);

        // 1. 严格纯便携：无写权限直接返回失败，不回退 C 盘、不弹 UAC
        if (!UpdateHandoffBuilder.CanWriteToDirectory(root))
        {
            return new UpdateDownloadResult(
                UpdateDownloadStatus.AccessDenied,
                null, null, null, null, primaryRelease.Source,
                safeManualUrl,
                $"软件目录无写入权限，更新失败（{root}）。请将软件移至可写目录或前往浏览器手动下载。");
        }

        var versionDir = Path.Combine(UpdateHandoffBuilder.GetUpdateRoot(root), $"v{primaryRelease.Version}");
        var tempZipPath = Path.Combine(versionDir, "package.zip.tmp");
        var stagedDir = Path.Combine(versionDir, "staged");

        try
        {
            Directory.CreateDirectory(versionDir);
            TryDeleteFile(tempZipPath);

            // 2. 构建候选源列表（必要时按需拉取 Gitee 保底 Release）
            var candidates = new List<ReleaseInfo> { primaryRelease };
            ReleaseInfo? fallbackFetched = null;
            bool fallbackAttempted = false;

            async Task<ReleaseInfo?> EnsureFallbackAsync()
            {
                if (fallbackAttempted) return fallbackFetched;
                fallbackAttempted = true;
                if (_fallbackProvider is null || primaryRelease.Source == _fallbackProvider.Source)
                    return null;

                var outcome = await _fallbackProvider.FetchLatestAsync(etag: null, cancellationToken).ConfigureAwait(false);
                if (outcome.Status == ProviderFetchStatus.Ok &&
                    outcome.Release is { } fb &&
                    fb.Version == primaryRelease.Version)
                {
                    fallbackFetched = fb;
                    candidates.Add(fb);
                    return fb;
                }

                return null;
            }

            // 3. 强制获取 SHA256SUMS.txt 与期望哈希（无校验和不允许自动更新）
            string? expectedSha = null;
            var checksumsErrors = new List<string>();
            var sawLoginWall = false;

            for (var i = 0; i < candidates.Count; i++)
            {
                var rel = candidates[i];
                if (rel.ChecksumsAsset is { } sumsAsset)
                {
                    var (text, loginWall, err) = await DownloadTextAsync(sumsAsset.DownloadUrl, cancellationToken)
                        .ConfigureAwait(false);
                    if (loginWall) sawLoginWall = true;
                    if (text is not null && rel.PackageAsset is { } pkgAsset)
                    {
                        expectedSha = ParseExpectedSha256(text, pkgAsset.Name);
                        if (expectedSha is not null) break;
                        checksumsErrors.Add($"{rel.Source} 的 SHA256SUMS.txt 未包含 {pkgAsset.Name}");
                    }
                    else if (!string.IsNullOrWhiteSpace(err))
                    {
                        checksumsErrors.Add($"{rel.Source}: {err}");
                    }
                }
                else
                {
                    checksumsErrors.Add($"{rel.Source} 缺少 SHA256SUMS.txt 资产");
                }

                if (i == candidates.Count - 1)
                    await EnsureFallbackAsync().ConfigureAwait(false);
            }

            if (expectedSha is null)
            {
                var manualUrl = GetSafeManualUrl(fallbackFetched ?? primaryRelease);
                return new UpdateDownloadResult(
                    sawLoginWall ? UpdateDownloadStatus.ManualDownloadRequired : UpdateDownloadStatus.VerificationFailed,
                    null, null, null, null, primaryRelease.Source,
                    manualUrl,
                    sawLoginWall
                        ? "无法自动获取校验清单（Gitee 需要登录下载），请前往浏览器手动下载。"
                        : "未获取到有效的 SHA256SUMS.txt 校验清单，已拒绝自动更新：" + string.Join("；", checksumsErrors));
            }

            // 4. 流式下载安装包 + 10s 停滞检测 + 校验
            var downloadErrors = new List<string>();
            ReleaseSource? successSource = null;

            for (var i = 0; i < candidates.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var rel = candidates[i];
                if (rel.PackageAsset is not { } pkgAsset)
                {
                    downloadErrors.Add($"{rel.Source} 缺少安装包资产");
                    if (i == candidates.Count - 1)
                        await EnsureFallbackAsync().ConfigureAwait(false);
                    continue;
                }

                var dl = await DownloadPackageOnceAsync(pkgAsset.DownloadUrl, rel.Source, tempZipPath, progress, cancellationToken)
                    .ConfigureAwait(false);

                if (dl.Status == SingleDownloadOutcome.Ok)
                {
                    successSource = rel.Source;
                    break;
                }

                TryDeleteFile(tempZipPath);
                if (dl.Status == SingleDownloadOutcome.LoginWall) sawLoginWall = true;
                if (!string.IsNullOrWhiteSpace(dl.Error))
                    downloadErrors.Add($"{rel.Source}: {dl.Error}");

                if (i == candidates.Count - 1)
                    await EnsureFallbackAsync().ConfigureAwait(false);
            }

            if (successSource is null)
            {
                var manualUrl = GetSafeManualUrl(fallbackFetched ?? primaryRelease);
                var status = sawLoginWall
                    ? UpdateDownloadStatus.ManualDownloadRequired
                    : UpdateDownloadStatus.Failed;
                var msg = sawLoginWall
                    ? "下载源需要浏览器登录验证（拦截了登录页），请点击前往浏览器手动下载。"
                    : "安装包下载失败：" + string.Join("；", downloadErrors);

                return new UpdateDownloadResult(status, null, null, expectedSha, null, null, manualUrl, msg);
            }

            // 5. 全文件 SHA-256 逐字节校验
            progress?.Report(new UpdateDownloadProgress(0, null, 0, successSource.Value, "正在校验 SHA-256…"));
            string actualSha;
            await using (var fs = new FileStream(tempZipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                var digest = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
                actualSha = Convert.ToHexString(digest).ToLowerInvariant();
            }

            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(tempZipPath);
                return new UpdateDownloadResult(
                    UpdateDownloadStatus.VerificationFailed,
                    null, null, expectedSha, actualSha, successSource.Value,
                    GetSafeManualUrl(fallbackFetched ?? primaryRelease),
                    $"安装包 SHA-256 校验不匹配，已删除临时文件（期望 {expectedSha[..12]}…，实际 {actualSha[..12]}…）。");
            }

            // 6. 安全解压（防 Zip-Slip + 限流）
            progress?.Report(new UpdateDownloadProgress(0, null, 0, successSource.Value, "正在解压更新包…"));
            TryDeleteDirectory(stagedDir);
            Directory.CreateDirectory(stagedDir);

            ExtractZipSafely(tempZipPath, stagedDir, cancellationToken);
            var effectiveRoot = UnwrapSingleTopDirectory(stagedDir);

            var expectedExe = Path.Combine(effectiveRoot, UpdateHandoffBuilder.AppExeRelativePath);
            if (!File.Exists(expectedExe))
            {
                TryDeleteDirectory(stagedDir);
                TryDeleteFile(tempZipPath);
                return new UpdateDownloadResult(
                    UpdateDownloadStatus.VerificationFailed,
                    null, null, expectedSha, actualSha, successSource.Value,
                    GetSafeManualUrl(fallbackFetched ?? primaryRelease),
                    $"更新包结构异常，缺少 {UpdateHandoffBuilder.AppExeRelativePath}");
            }

            TryDeleteFile(tempZipPath);
            return new UpdateDownloadResult(
                UpdateDownloadStatus.Ready,
                stagedDir,
                effectiveRoot,
                expectedSha,
                actualSha,
                successSource.Value,
                GetSafeManualUrl(fallbackFetched ?? primaryRelease),
                null);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempZipPath);
            TryDeleteDirectory(stagedDir);
            return new UpdateDownloadResult(
                UpdateDownloadStatus.Cancelled,
                null, null, null, null, null, safeManualUrl,
                "已取消下载更新。");
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDeleteFile(tempZipPath);
            TryDeleteDirectory(stagedDir);
            return new UpdateDownloadResult(
                UpdateDownloadStatus.AccessDenied,
                null, null, null, null, null, safeManualUrl,
                $"软件目录无写入权限，更新失败：{ex.Message}");
        }
        catch (InvalidDataException ex)
        {
            TryDeleteFile(tempZipPath);
            TryDeleteDirectory(stagedDir);
            return new UpdateDownloadResult(
                UpdateDownloadStatus.VerificationFailed,
                null, null, null, null, null, safeManualUrl,
                $"更新包安全校验未通过：{ex.Message}");
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempZipPath);
            TryDeleteDirectory(stagedDir);
            return new UpdateDownloadResult(
                UpdateDownloadStatus.Failed,
                null, null, null, null, null, safeManualUrl,
                $"更新准备失败：{ex.Message}");
        }
    }

    public static string? ParseExpectedSha256(string checksumsText, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(targetFileName))
            return null;

        var trimmedText = checksumsText.TrimStart('\uFEFF');
        var lines = trimmedText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length < 66) continue;

            var hash = line[..64];
            if (!IsHex64(hash)) continue;

            var rest = line[64..].TrimStart();
            if (rest.StartsWith('*')) rest = rest[1..];
            if (rest.StartsWith("./", StringComparison.Ordinal) || rest.StartsWith(".\\", StringComparison.Ordinal))
                rest = rest[2..];

            rest = rest.Trim();
            if (string.Equals(rest, targetFileName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(rest), targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }

        return null;
    }

    private enum SingleDownloadOutcome { Ok, LoginWall, Failed }

    private readonly record struct SingleDownloadResult(SingleDownloadOutcome Status, string? Error);

    private async Task<(HttpResponseMessage? Response, Uri? FinalUri, bool LoginWall, string? Error)> SendWithValidatedRedirectsAsync(
        string url,
        CancellationToken cancellationToken,
        int maxRedirects = 5)
    {
        var currentUrl = url;
        for (var hop = 0; hop <= maxRedirects; hop++)
        {
            if (!UpdateHandoffBuilder.IsAllowedDownloadUrl(currentUrl, out var safeUri) || safeUri is null)
                return (null, null, false, $"下载链接不在 HTTPS 白名单内：{currentUrl}");

            using var request = new HttpRequestMessage(HttpMethod.Get, safeUri);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            var finalUri = response.RequestMessage?.RequestUri ?? safeUri;
            if (!UpdateHandoffBuilder.IsAllowedDownloadUrl(finalUri.AbsoluteUri, out _))
            {
                var loginWall = IsLoginWallResponse(response, finalUri);
                response.Dispose();
                return (null, finalUri, loginWall, loginWall ? "返回登录墙或网页" : "下载连接被重定向至非允许地址");
            }

            if (IsRedirectStatus(response.StatusCode) && response.Headers.Location is { } location)
            {
                var nextUri = location.IsAbsoluteUri ? location : new Uri(finalUri, location);
                response.Dispose();
                if (hop == maxRedirects)
                    return (null, nextUri, false, $"重定向次数超过上限 ({maxRedirects})");
                if (nextUri.AbsolutePath.Contains("/login", StringComparison.OrdinalIgnoreCase))
                    return (null, nextUri, true, "返回登录墙或网页");
                currentUrl = nextUri.AbsoluteUri;
                continue;
            }

            return (response, finalUri, false, null);
        }

        return (null, null, false, $"重定向次数超过上限 ({maxRedirects})");
    }

    private static bool IsRedirectStatus(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private async Task<(string? Text, bool LoginWall, string? Error)> DownloadTextAsync(
        string url, CancellationToken cancellationToken)
    {
        using var stallCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stallCts.CancelAfter(_stallTimeout);

        try
        {
            var (response, finalUri, redirectLoginWall, redirectErr) =
                await SendWithValidatedRedirectsAsync(url, stallCts.Token).ConfigureAwait(false);
            if (response is null)
                return (null, redirectLoginWall, redirectErr);

            using var resp = response;
            if (IsLoginWallResponse(resp, finalUri))
                return (null, true, "返回登录墙或网页");

            if (!IsHttps(finalUri))
                return (null, false, "校验清单请求被降级为非 HTTPS");

            if (!resp.IsSuccessStatusCode)
                return (null, false, $"HTTP {(int)resp.StatusCode}");

            await using var stream = await resp.Content.ReadAsStreamAsync(stallCts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            await BoundedStreamCopier.CopyAsync(stream, ms, MaxChecksumsBytes, "SHA256SUMS.txt", stallCts.Token)
                .ConfigureAwait(false);

            return (Encoding.UTF8.GetString(ms.ToArray()), false, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, false, "获取校验清单超时");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, false, ex.Message);
        }
    }

    private async Task<SingleDownloadResult> DownloadPackageOnceAsync(
        string url,
        ReleaseSource source,
        string tempZipPath,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerCts.CancelAfter(_stallTimeout);

        try
        {
            var (response, finalUri, redirectLoginWall, redirectErr) =
                await SendWithValidatedRedirectsAsync(url, headerCts.Token).ConfigureAwait(false);
            if (response is null)
            {
                return new SingleDownloadResult(
                    redirectLoginWall ? SingleDownloadOutcome.LoginWall : SingleDownloadOutcome.Failed,
                    redirectErr);
            }

            using var resp = response;
            if (IsLoginWallResponse(resp, finalUri))
                return new SingleDownloadResult(SingleDownloadOutcome.LoginWall, "拦截到登录页或 text/html 响应");

            if (!IsHttps(finalUri))
                return new SingleDownloadResult(SingleDownloadOutcome.Failed, "下载连接被降级为非 HTTPS");

            if (!resp.IsSuccessStatusCode)
                return new SingleDownloadResult(SingleDownloadOutcome.Failed, $"HTTP {(int)resp.StatusCode}");

            var totalBytes = resp.Content.Headers.ContentLength;
            if (totalBytes is > MaxPackageBytes)
                return new SingleDownloadResult(SingleDownloadOutcome.Failed, $"安装包过大（超过 {MaxPackageBytes / 1024 / 1024} MB）");

            await using var remote = await resp.Content.ReadAsStreamAsync(headerCts.Token).ConfigureAwait(false);
            await using var local = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            var magic = new byte[4];
            var magicRead = 0;
            long downloaded = 0;
            var sw = Stopwatch.StartNew();
            var lastReportMs = 0L;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (sw.Elapsed > MaxTotalDownloadDuration)
                    return new SingleDownloadResult(SingleDownloadOutcome.Failed, $"下载总耗时超过上限（{MaxTotalDownloadDuration.TotalMinutes:0} 分钟）");

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                readCts.CancelAfter(_stallTimeout);

                int read;
                try
                {
                    read = await remote.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return new SingleDownloadResult(SingleDownloadOutcome.Failed, $"下载停滞超过 {_stallTimeout.TotalSeconds:0} 秒");
                }

                if (read <= 0) break;

                // 校验 2：前 4 字节必须为 ZIP 魔数 PK\x03\x04
                if (magicRead < 4)
                {
                    var take = Math.Min(4 - magicRead, read);
                    Array.Copy(buffer, 0, magic, magicRead, take);
                    magicRead += take;
                    if (magicRead == 4 && !magic.AsSpan().SequenceEqual(ZipMagic))
                        return new SingleDownloadResult(SingleDownloadOutcome.Failed, "文件头不是有效的 ZIP 压缩包（PK\\x03\\x04）");
                }

                downloaded += read;
                if (downloaded > MaxPackageBytes)
                    return new SingleDownloadResult(SingleDownloadOutcome.Failed, $"下载流超过上限 {MaxPackageBytes / 1024 / 1024} MB");

                await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

                var elapsedMs = sw.ElapsedMilliseconds;
                if (progress is not null && (elapsedMs - lastReportMs >= 80 || downloaded == totalBytes))
                {
                    lastReportMs = elapsedMs;
                    var speed = elapsedMs > 0 ? downloaded / (elapsedMs / 1000.0) : 0;
                    progress.Report(new UpdateDownloadProgress(downloaded, totalBytes, speed, source, "正在下载更新包…"));
                }
            }

            if (magicRead < 4 || !magic.AsSpan().SequenceEqual(ZipMagic))
                return new SingleDownloadResult(SingleDownloadOutcome.Failed, "下载文件不完整或不是有效 ZIP");

            await local.FlushAsync(cancellationToken).ConfigureAwait(false);
            progress?.Report(new UpdateDownloadProgress(downloaded, totalBytes ?? downloaded, 0, source, "下载完成"));
            return new SingleDownloadResult(SingleDownloadOutcome.Ok, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SingleDownloadResult(SingleDownloadOutcome.Failed, $"连接超时（{_stallTimeout.TotalSeconds:0} 秒）");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SingleDownloadResult(SingleDownloadOutcome.Failed, ex.Message);
        }
    }

    public static void ExtractZipSafely(string zipPath, string destinationDir, CancellationToken cancellationToken = default)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDir));
        var rootWithSep = fullRoot + Path.DirectorySeparatorChar;
        long totalWritten = 0;
        var entryCount = 0;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            entryCount++;
            if (entryCount > MaxExtractedEntries)
                throw new InvalidDataException($"更新包条目数超过上限 {MaxExtractedEntries}");

            var normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(normalized)) continue;
            if (Path.IsPathRooted(normalized))
                throw new InvalidDataException($"检测到绝对路径条目：{entry.FullName}");

            var segments = normalized.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            foreach (var seg in segments)
            {
                if (seg == ".." || seg == ".")
                    throw new InvalidDataException($"检测到路径穿越条目：{entry.FullName}");
                if (seg.IndexOf(':') >= 0)
                    throw new InvalidDataException($"检测到非法盘符条目：{entry.FullName}");
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullRoot, normalized));
            if (!targetPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(targetPath, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"检测到 Zip-Slip 越界条目：{entry.FullName}");
            }

            // 拦截 POSIX 软链接属性
            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException($"检测到符号链接条目：{entry.FullName}");

            if (normalized.EndsWith(Path.DirectorySeparatorChar))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var remaining = MaxExtractedTotalBytes - totalWritten;
            var limit = Math.Min(MaxExtractedFileBytes, remaining);
            if (limit < 0)
                throw new InvalidDataException($"更新包总解压大小超过上限 {MaxExtractedTotalBytes / 1024 / 1024} MB");

            using (var entryStream = entry.Open())
            using (var outStream = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                totalWritten += BoundedStreamCopier.Copy(entryStream, outStream, limit, entry.FullName, cancellationToken);
            }

            if (entry.LastWriteTime != default)
            {
                try { File.SetLastWriteTimeUtc(targetPath, entry.LastWriteTime.UtcDateTime); }
                catch { /* 极端异常忽略 */ }
            }
        }
    }

    private static string UnwrapSingleTopDirectory(string stagedDir)
    {
        var entries = Directory.GetFileSystemEntries(stagedDir);
        if (entries.Length == 1 && Directory.Exists(entries[0]))
            return entries[0];

        return stagedDir;
    }

    private static bool IsLoginWallResponse(HttpResponseMessage response, Uri? requestUri)
    {
        var finalUri = response.RequestMessage?.RequestUri ?? requestUri;
        var isGiteeHost = finalUri is not null &&
            (string.Equals(finalUri.Host, "gitee.com", StringComparison.OrdinalIgnoreCase) ||
             finalUri.Host.EndsWith(".gitee.com", StringComparison.OrdinalIgnoreCase));

        if (isGiteeHost && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return true;

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (!string.IsNullOrWhiteSpace(mediaType) &&
            mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (finalUri is not null &&
            finalUri.AbsolutePath.Contains("/login", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool IsHttps(Uri? uri) =>
        uri is not null && string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    private static string? GetSafeManualUrl(ReleaseInfo release) =>
        UpdateHandoffBuilder.IsAllowedExternalUrl(release.HtmlUrl, out var safe) ? safe!.AbsoluteUri : null;

    private static bool IsHex64(string value)
    {
        if (value.Length != 64) return false;
        foreach (var ch in value)
        {
            var ok = (ch is >= '0' and <= '9') || (ch is >= 'a' and <= 'f') || (ch is >= 'A' and <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception) { /* 忽略 */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception) { /* 忽略 */ }
    }
}
