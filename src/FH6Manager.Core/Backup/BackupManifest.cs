namespace FH6Manager.Core.Backup;

public sealed record BackupFileEntry(string Path, long Bytes, string Sha256);

public sealed record BackupManifest(
    string Schema,
    string ProfileKey,
    string? AccountId,
    string? SaveVersion,
    string VersionFolder,
    int FileCount,
    long TotalBytes,
    DateTimeOffset CreatedAt,
    string Fingerprint,
    IReadOnlyList<BackupFileEntry> Files);

public sealed record BackupSummary(string ProfileKey, string ArchivePath, long ArchiveBytes, BackupManifest Manifest)
{
    public string Directory => System.IO.Path.GetDirectoryName(ArchivePath) ?? string.Empty;
}

public sealed record BackupVerification(bool Ok, int Checked, int Missing, int Mismatched, IReadOnlyList<string> Errors)
{
    public override string ToString() => Ok
        ? $"校验通过（{Checked} 个文件）"
        : $"校验失败：缺失 {Missing}，不一致 {Mismatched}";
}

/// <summary>恢复结果：完全成功 / 已回滚 / 回滚失败（需要用快照人工恢复）。</summary>
public enum RestoreOutcome
{
    Success,
    RolledBack,
    RollbackFailed,
}

public sealed record RestoreResult(
    int Copied,
    int Deleted,
    int Verified,
    string? PreRestoreArchive,
    RestoreOutcome Outcome = RestoreOutcome.Success,
    string? Error = null,
    string? RecoveryPath = null);
