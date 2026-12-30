using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace FH6Manager.Core.Updates;

public sealed class GitHubReleaseProvider : IReleaseProvider
{
    public const string DefaultEndpoint = "https://api.github.com/repos/Suyunbai98/Forza-Toolkit/releases/latest";

    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly TimeSpan _timeout;
    private readonly string _userAgent;

    public GitHubReleaseProvider(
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

    public ReleaseSource Source => ReleaseSource.GitHub;

    public async Task<ProviderFetchOutcome> FetchLatestAsync(string? etag, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_timeout);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _endpoint);
            request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            if (!string.IsNullOrWhiteSpace(etag))
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                var nextEtag = response.Headers.ETag?.ToString() ?? etag;
                return new ProviderFetchOutcome(ProviderFetchStatus.NotModified, Source, ETag: nextEtag);
            }

            if (IsRateLimited(response))
            {
                return new ProviderFetchOutcome(
                    ProviderFetchStatus.RateLimited,
                    Source,
                    Error: $"GitHub API 限流（HTTP {(int)response.StatusCode}）");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ProviderFetchOutcome(
                    ProviderFetchStatus.Unavailable,
                    Source,
                    Error: $"GitHub 返回 HTTP {(int)response.StatusCode}");
            }

            var json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var dto = JsonSerializer.Deserialize(json, ReleaseJsonContext.Default.GitHubReleaseDto);
            if (dto is null || string.IsNullOrWhiteSpace(dto.TagName))
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "GitHub 响应缺少 tag_name");

            if (dto.Draft || dto.PreRelease)
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "GitHub 最新 Release 为草稿或预发布");

            if (!AppVersion.TryParse(dto.TagName, out var version))
                return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: $"无法解析 GitHub 版本号：{dto.TagName}");

            var (pkg, sums) = ReleaseAssetSelector.Select(dto.Assets);
            var htmlUrl = !string.IsNullOrWhiteSpace(dto.HtmlUrl)
                ? dto.HtmlUrl
                : $"https://github.com/Suyunbai98/Forza-Toolkit/releases/tag/{Uri.EscapeDataString(dto.TagName)}";

            var release = new ReleaseInfo(
                dto.TagName,
                version,
                string.IsNullOrWhiteSpace(dto.Name) ? dto.TagName : dto.Name,
                dto.Body ?? string.Empty,
                htmlUrl,
                dto.PublishedAt,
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
            return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: "GitHub 请求超时");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return new ProviderFetchOutcome(ProviderFetchStatus.Unavailable, Source, Error: $"GitHub 请求失败：{ex.Message}");
        }
    }

    private static bool IsRateLimited(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests) return true;
        if (response.StatusCode != HttpStatusCode.Forbidden) return false;

        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var values))
        {
            foreach (var v in values)
            {
                if (string.Equals(v.Trim(), "0", StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }
}

internal static class SharedHttp
{
    public static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
}
