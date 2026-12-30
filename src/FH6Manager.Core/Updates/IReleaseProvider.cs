namespace FH6Manager.Core.Updates;

/// <summary>
/// Release 元数据来源抽象，方便主/备源切换与后续扩展自定义镜像。
/// </summary>
public interface IReleaseProvider
{
    ReleaseSource Source { get; }

    Task<ProviderFetchOutcome> FetchLatestAsync(string? etag, CancellationToken cancellationToken = default);
}
