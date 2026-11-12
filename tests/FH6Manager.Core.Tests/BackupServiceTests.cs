using FH6Manager.Core.Backup;
using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class BackupServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6bkp_" + Guid.NewGuid().ToString("N"));
    private readonly string _save;
    private readonly BackupService _service;
    private readonly SaveProfile _profile;

    public BackupServiceTests()
    {
        _save = Path.Combine(_root, "save");
        Directory.CreateDirectory(Path.Combine(_save, "Tuning_0001_20260101000000"));
        Directory.CreateDirectory(Path.Combine(_save, "Livery_0001_20260101000000"));
        File.WriteAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"), [1, 2, 3, 4]);
        File.WriteAllBytes(Path.Combine(_save, "Livery_0001_20260101000000", "C_livery"), [9, 8, 7]);

        _service = new BackupService(Path.Combine(_root, "backups"));
        _profile = new SaveProfile
        {
            Key = "u_test",
            AccountId = "test",
            DisplayName = "test",
            Location = new SaveLocation
            {
                ContainersRoot = _save,
                PgsUserRoot = Path.Combine(_root, "pgs"),
                CurrentLink = _save,
                VersionFolder = "1",
                SaveVersion = "guid",
            },
            ContainerCount = 2,
            TotalBytes = 7,
            LastModified = DateTimeOffset.Now,
            GameRunning = false,
        };
    }

    [Fact]
    public void CreatesVerifiesAndOverwritesSingleSlot()
    {
        var first = _service.Create(_profile);
        Assert.True(_service.Verify("u_test").Ok);
        Assert.Equal(2, first.Manifest.FileCount);

        // 改写存档后再次备份：仍然只有一个槽位，且是新内容
        File.WriteAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"), [5, 5, 5]);
        var second = _service.Create(_profile);

        Assert.True(_service.Verify("u_test").Ok);
        Assert.Single(Directory.GetDirectories(_service.Root));
        Assert.Equal(second.Manifest.CreatedAt, _service.Get("u_test")!.Manifest.CreatedAt);

        var backedUp = File.ReadAllBytes(Path.Combine(_service.FilesDirectoryFor("u_test"),
            "Tuning_0001_20260101000000", "Data"));
        Assert.Equal(new byte[] { 5, 5, 5 }, backedUp);
    }

    [Fact]
    public void RestoreMirrorsFilesAndKeepsSafetySnapshot()
    {
        _service.Create(_profile);

        File.Delete(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"));
        Directory.CreateDirectory(Path.Combine(_save, "Bogus"));
        File.WriteAllText(Path.Combine(_save, "Bogus", "x.bin"), "junk");

        var result = _service.Restore(_profile);

        Assert.Equal(2, result.Verified);
        Assert.Equal(1, result.Deleted);
        Assert.True(File.Exists(Path.Combine(_save, "Tuning_0001_20260101000000", "Data")));
        Assert.False(Directory.Exists(Path.Combine(_save, "Bogus")));
        Assert.NotNull(result.PreRestoreDirectory);
        Assert.True(Directory.Exists(result.PreRestoreDirectory));
    }

    [Fact]
    public void RestoreRefusesWhenGameRunning()
    {
        _service.Create(_profile);
        var running = _profile with { GameRunning = true };
        Assert.Throws<InvalidOperationException>(() => _service.Restore(running));
    }

    [Fact]
    public void VerifyDetectsTampering()
    {
        _service.Create(_profile);
        File.WriteAllBytes(Path.Combine(_service.FilesDirectoryFor("u_test"),
            "Tuning_0001_20260101000000", "Data"), [0, 0]);

        var result = _service.Verify("u_test");
        Assert.False(result.Ok);
        Assert.Equal(1, result.Mismatched);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
