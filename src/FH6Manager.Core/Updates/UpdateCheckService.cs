namespace FH6Manager.Core.Updates;

/// <summary>
/// 双源更新检查协调器：GitHub 主源优先，超时/网络异常/5xx/限流自动回退 Gitee；
/// 支持分源 ETag 304 复用、自动检查 12 小时冷却与跳过版本过滤。
/// </summary>
public sealed class UpdateCheckService
{
    public static readonly TimeSpan DefaultCooldown = TimeSpan.FromHours(12);

    private readonly IReadOnlyList<IReleaseProvider> _providers;
    private readonly UpdateCacheStore _cacheStore;
    private readonly Func<DateTimeOffset> _utcNow;

    public UpdateCheckService(
        IReadOnlyList<IReleaseProvider>? providers = null,
        UpdateCacheStore? cacheStore = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _providers = providers ?? [new GitHubReleaseProvider(), new GiteeReleaseProvider()];
        _cacheStore = cacheStore ?? new UpdateCacheStore();
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<UpdateCheckResult> CheckAsync(
        AppVersion currentVersion,
        UpdateCheckOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new UpdateCheckOptions();
        var cooldown = options.Cooldown ?? DefaultCooldown;
        var now = _utcNow();
        var cache = _cacheStore.Load();

        // 自动检查命中 12 小时冷却窗口时直接复用缓存评估，不发网络请求（防系统时钟回拨导致永久禁检）
        if (!options.Force && cache.LastCheckUtc is { } lastCheck && now >= lastCheck && (now - lastCheck) < cooldown)
        {
            var cached = GetPreferredCachedRelease(cache);
            if (cached is not null)
            {
                return Evaluate(currentVersion, cached, cached.Source, fromCache: true, options, lastCheck);
            }
        }

        var sawRateLimit = false;
        var errors = new List<string>();

        foreach (var provider in _providers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (etag, cachedRelease) = GetSourceCache(cache, provider.Source);
            // 仅当该源已有对应缓存快照时才附加 If-None-Match，防止 304 无缓存可复用
            var requestEtag = cachedRelease is not null ? etag : null;

            var outcome = await provider.FetchLatestAsync(requestEtag, cancellationToken).ConfigureAwait(false);
            if (outcome.Status == ProviderFetchStatus.Ok && outcome.Release is { } release)
            {
                SetSourceCache(cache, provider.Source, outcome.ETag, release);
                cache.LastCheckUtc = now;
                cache.LastHitSource = provider.Source;
                _cacheStore.Save(cache);
                return Evaluate(currentVersion, release, provider.Source, fromCache: false, options, now);
            }

            if (outcome.Status == ProviderFetchStatus.NotModified && cachedRelease is not null)
            {
                if (!string.IsNullOrWhiteSpace(outcome.ETag))
                    SetSourceETag(cache, provider.Source, outcome.ETag);
                cache.LastCheckUtc = now;
                cache.LastHitSource = provider.Source;
                _cacheStore.Save(cache);
                return Evaluate(currentVersion, cachedRelease, provider.Source, fromCache: true, options, now);
            }

            if (outcome.Status == ProviderFetchStatus.RateLimited)
                sawRateLimit = true;

            if (!string.IsNullOrWhiteSpace(outcome.Error))
                errors.Add(outcome.Error);
        }

        var combinedError = errors.Count > 0 ? string.Join("；", errors) : "所有更新源均不可用";
        var status = sawRateLimit ? UpdateCheckStatus.RateLimited : UpdateCheckStatus.Failed;
        return new UpdateCheckResult(status, currentVersion, null, null, false, false, combinedError, now);
    }

    private static UpdateCheckResult Evaluate(
        AppVersion currentVersion,
        ReleaseInfo release,
        ReleaseSource source,
        bool fromCache,
        UpdateCheckOptions options,
        DateTimeOffset checkedAt)
    {
        if (release.Version <= currentVersion)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                currentVersion,
                release,
                source,
                fromCache,
                WasSkipped: false,
                Error: null,
                checkedAt);
        }

        if (!options.Force &&
            !string.IsNullOrWhiteSpace(options.SkippedVersion) &&
            AppVersion.TryParse(options.SkippedVersion, out var skipped) &&
            release.Version <= skipped)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.UpToDate,
                currentVersion,
                release,
                source,
                fromCache,
                WasSkipped: true,
                Error: null,
                checkedAt);
        }

        return new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            currentVersion,
            release,
            source,
            fromCache,
            WasSkipped: false,
            Error: null,
            checkedAt);
    }

    private static ReleaseInfo? GetPreferredCachedRelease(UpdateCacheState cache)
    {
        if (cache.LastHitSource == ReleaseSource.Gitee)
            return cache.GiteeCachedRelease?.ToRelease() ?? cache.GitHubCachedRelease?.ToRelease();

        return cache.GitHubCachedRelease?.ToRelease() ?? cache.GiteeCachedRelease?.ToRelease();
    }

    private static (string? ETag, ReleaseInfo? Release) GetSourceCache(UpdateCacheState cache, ReleaseSource source) =>
        source switch
        {
            ReleaseSource.GitHub => (cache.GitHubETag, cache.GitHubCachedRelease?.ToRelease()),
            ReleaseSource.Gitee => (cache.GiteeETag, cache.GiteeCachedRelease?.ToRelease()),
            _ => (null, null),
        };

    private static void SetSourceCache(UpdateCacheState cache, ReleaseSource source, string? etag, ReleaseInfo release)
    {
        var snapshot = CachedReleaseSnapshot.FromRelease(release);
        switch (source)
        {
            case ReleaseSource.GitHub:
                cache.GitHubETag = etag;
                cache.GitHubCachedRelease = snapshot;
                break;
            case ReleaseSource.Gitee:
                cache.GiteeETag = etag;
                cache.GiteeCachedRelease = snapshot;
                break;
        }
    }

    private static void SetSourceETag(UpdateCacheState cache, ReleaseSource source, string? etag)
    {
        switch (source)
        {
            case ReleaseSource.GitHub:
                cache.GitHubETag = etag;
                break;
            case ReleaseSource.Gitee:
                cache.GiteeETag = etag;
                break;
        }
    }
}
