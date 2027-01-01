using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FH6Manager.Core.IO;

namespace FH6Manager.Core.Updates;

public sealed class GiteeReleaseProvider : IReleaseProvider
{
    public const string DefaultEndpoint = "https://gitee.com/api/v5/repos/suyunbai/Forza-Toolkit/releases/latest";
    private const long MaxApiResponseBytes = 2L * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly TimeSpan _timeout;
    private readonly string _userAgent;

    public GiteeReleaseProvider(
        HttpClient? httpClient = null,
        string endpoint = DefaultEndpoint,
        TimeSpan? timeout = null,
        AppVersion? clientVersion = null)
    {
        _http = httpClient ?? SharedHttp.Client;
        _endpoint = endpoint;
        _timeout = timeout ?? TimeSpan.FromSeconds(5);
        var ver = clientVersion ?? AppVersion.GetCurrentVersion();
        _userAgent = $"Forza-Toolkit/{ver}";
    }

    public ReleaseSource Source => ReleaseSource.Gitee;

    public async Task<ProviderFetchOutcome> FetchLatestAsync(string? etag, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _endpoint);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            if (!string.IsNullOrWhiteSpace(etag))
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);

            var finalUri = response.RequestMessage?.RequestUri ?? request.RequestUri;
            if (finalUri is null || !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "Gitee 请求被降级为非 HTTPS");

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                var nextEtag = response.Headers.ETag?.ToString() ?? etag;
                return new ProviderFetchOutcome(ProviderFetchStatus.NotModified, Source, ETag: nextEtag);
            }

            if (response.StatusCode is HttpStatusCode.TooManyRequests)
            {
                return new ProviderFetchOutcome(
                    ProviderFetchStatus.RateLimited,
                    Source,
                    Error: $"Gitee API 限流（HTTP {(int)response.StatusCode}）");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ProviderFetchOutcome(
                    ProviderFetchStatus.Unavailable,
                    Source,
                    Error: $"Gitee 返回 HTTP {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            await BoundedStreamCopier.CopyAsync(stream, ms, MaxApiResponseBytes, "Gitee Release JSON", cts.Token).ConfigureAwait(false);
            var json = Encoding.UTF8.GetString(ms.ToArray());
            var dto = JsonSerializer.Deserialize(json, ReleaseJsonContext.Default.GiteeReleaseDto);
            if (dto is null || string.IsNullOrWhiteSpace(dto.TagName))
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "Gitee 响应缺少 tag_name");

            if (!AppVersion.TryParse(dto.TagName, out var version))
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: $"无法解析 Gitee 版本号：{dto.TagName}");

            if (dto.PreRelease || version.IsPreRelease)
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "Gitee 最新 Release 为预发布版本");

            var (pkg, sums) = ReleaseAssetSelector.Select(dto.Assets);
            var htmlUrl = !string.IsNullOrWhiteSpace(dto.HtmlUrl)
                ? dto.HtmlUrl
                : $"https://gitee.com/suyunbai/Forza-Toolkit/releases/tag/{Uri.EscapeDataString(dto.TagName)}";

            var release = new ReleaseInfo(
                dto.TagName,
                version,
                string.IsNullOrWhiteSpace(dto.Name) ? dto.TagName : dto.Name,
                dto.Body ?? string.Empty,
                htmlUrl,
                dto.PublishedAt ?? dto.CreatedAt,
                dto.PreRelease,
                Source,
                pkg,
                sums);

            return new ProviderFetchOutcome(
                ProviderFetchStatus.Ok,
                Source,
                release,
                response.Headers.ETag?.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "Gitee 请求超时");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException)
        {
            return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: $"Gitee 请求失败：{ex.Message}");
        }
    }
}
