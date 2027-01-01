using System.IO.Compression;
using System.Security.Cryptography;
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
    public void CreatesZipAndVerifies()
    {
        var summary = _service.Create(_profile);

        Assert.True(File.Exists(summary.ArchivePath));
        Assert.EndsWith(".zip", summary.ArchivePath);
        Assert.Equal(2, summary.Manifest.FileCount);
        Assert.True(_service.Verify("u_test").Ok);

        using var zip = ZipFile.OpenRead(summary.ArchivePath);
        Assert.NotNull(zip.GetEntry("manifest.json"));
        Assert.NotNull(zip.GetEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data"));
        Assert.NotNull(zip.GetEntry("u_test/current/"));
        Assert.NotNull(zip.GetEntry("u_test/1/ContainersRoot/Livery_0001_20260101000000/"));
        Assert.NotNull(zip.GetEntry("恢复说明.txt"));
        Assert.NotNull(zip.GetEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data"));
    }

    [Fact]
    public void CreateUsesSinglePassHashAndTieredCompression()
    {
        var rnd = new byte[4096];
        new Random(42).NextBytes(rnd);
        var webpPath = Path.Combine(_save, "Livery_0001_20260101000000", "thumb.webp");
        File.WriteAllBytes(webpPath, rnd);
        var headerPath = Path.Combine(_save, "Tuning_0001_20260101000000", "header");
        File.WriteAllText(headerPath, new string('A', 8192));

        var summary = _service.Create(_profile);

        Assert.True(_service.Verify("u_test").Ok);
        using var zip = ZipFile.OpenRead(summary.ArchivePath);
        var webp = zip.GetEntry("u_test/1/ContainersRoot/Livery_0001_20260101000000/thumb.webp")!;
        var header = zip.GetEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/header")!;
        Assert.Equal(rnd.Length, webp.CompressedLength);   // 已压缩资产：NoCompression
        Assert.True(header.CompressedLength < 8192);       // 文本：Fastest

        var headerHash = summary.Manifest.Files.Single(f => f.Path.EndsWith("/header", StringComparison.Ordinal)).Sha256;
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(headerPath))).ToLowerInvariant(), headerHash);
    }

    [Fact]
    public void OverwriteKeepsSingleArchive()
    {
        _service.Create(_profile);
        File.WriteAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"), [5, 5, 5]);
        var second = _service.Create(_profile);

        Assert.Single(Directory.GetFiles(_service.Root, "*.zip"));
        Assert.True(_service.Verify("u_test").Ok);

        using var zip = ZipFile.OpenRead(second.ArchivePath);
        using var stream = zip.GetEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        Assert.Equal(new byte[] { 5, 5, 5 }, buffer.ToArray());
    }

    [Fact]
    public void RestoreIsByteIdenticalAndMirrors()
    {
        _service.Create(_profile);

        File.Delete(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"));
        Directory.CreateDirectory(Path.Combine(_save, "Bogus"));
        File.WriteAllText(Path.Combine(_save, "Bogus", "x.bin"), "junk");

        var result = _service.Restore(_profile);

        Assert.Equal(RestoreOutcome.Success, result.Outcome);
        Assert.Equal(2, result.Verified);
        Assert.Equal(1, result.Deleted);
        Assert.Empty(Directory.GetDirectories(_root, ".fh6restore-*"));
        Assert.Equal(new byte[] { 1, 2, 3, 4 },
            File.ReadAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data")));
        Assert.False(Directory.Exists(Path.Combine(_save, "Bogus")));
        Assert.True(File.Exists(result.PreRestoreArchive));
    }

    [Fact]
    public void RestoreRefusesWhenLiveProbeReportsGameRunning()
    {
        _service.Create(_profile);
        var svc = new BackupService(Path.Combine(_root, "backups"), () => true);

        // 即使快照说未运行，实时探测到运行也必须阻止。
        Assert.Throws<InvalidOperationException>(() => svc.Restore(_profile with { GameRunning = false }));
    }

    [Fact]
    public void StaleRunningSnapshotDoesNotBlockAfterGameExited()
    {
        _service.Create(_profile);
        var svc = new BackupService(Path.Combine(_root, "backups"), () => false);

        // 快照过期（true），实时检测已退出：允许恢复。
        var result = svc.Restore(_profile with { GameRunning = true });

        Assert.Equal(RestoreOutcome.Success, result.Outcome);
    }

    [Fact]
    public void RestoreRechecksGameBeforeSnapshot()
    {
        _service.Create(_profile);
        var calls = 0;
        var svc = new BackupService(Path.Combine(_root, "backups"), () => ++calls >= 2);

        Assert.Throws<InvalidOperationException>(() => svc.Restore(_profile));

        // 第二次检测发生在创建快照前：不应生成 .prerestore 备份。
        Assert.Single(Directory.GetFiles(_service.Root, "*.zip"));
    }

    [Fact]
    public void RestoreRechecksGameBeforeWritingTarget()
    {
        _service.Create(_profile);
        File.WriteAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"), [7, 7, 7]);
        Directory.CreateDirectory(Path.Combine(_save, "Bogus"));
        File.WriteAllText(Path.Combine(_save, "Bogus", "x.bin"), "junk");

        var calls = 0;
        var svc = new BackupService(Path.Combine(_root, "backups"), () => ++calls >= 3);

        Assert.Throws<InvalidOperationException>(() => svc.Restore(_profile));

        // 第三次检测在 ApplyStaged 前：目标未被修改，暂存目录已清理。
        Assert.Equal(new byte[] { 7, 7, 7 },
            File.ReadAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data")));
        Assert.True(File.Exists(Path.Combine(_save, "Bogus", "x.bin")));
        Assert.Empty(Directory.GetDirectories(_root, ".fh6restore-*"));
    }

    [Fact]
    public void ExtractToStagingRejectsDataBeyondManifestSize()
    {
        var archive = Path.Combine(_root, "forged.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data");
            using var stream = entry.Open();
            stream.Write(new byte[200]);
        }

        // 清单声明 4 字节，但实际解压流有 200 字节（模拟被伪造的 ZIP 元数据）。
        var manifest = new BackupManifest(
            BackupService.Schema, "u_test", "test", "guid", "1", 1, 4, DateTimeOffset.Now, "fp",
            [new BackupFileEntry("Tuning_0001_20260101000000/Data", 4, new string('0', 64))]);

        var staging = Path.Combine(_root, "forged-staging");
        Directory.CreateDirectory(staging);

        var ex = Assert.Throws<InvalidDataException>(
            () => BackupService.ExtractToStaging(archive, manifest, staging, null));

        Assert.Contains("超过大小上限", ex.Message);
    }

    [Fact]
    public void VerifyDetectsTampering()
    {
        var summary = _service.Create(_profile);

        using (var zip = ZipFile.Open(summary.ArchivePath, ZipArchiveMode.Update))
        {
            zip.GetEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data")!.Delete();
            using var stream = zip.CreateEntry("u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data").Open();
            stream.Write(new byte[] { 0, 0 });
        }

        var result = _service.Verify("u_test");
        Assert.False(result.Ok);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void ExportCopiesArchive()
    {
        var summary = _service.Create(_profile);
        var destination = Path.Combine(_root, "export", "backup.zip");

        var path = _service.Export("u_test", destination);

        Assert.True(File.Exists(path));
        Assert.Equal(new FileInfo(summary.ArchivePath).Length, new FileInfo(path).Length);
    }

    [Fact]
    public void RestoreRollsBackWhenTargetFileIsLocked()
    {
        _service.Create(_profile);

        var tuning = Path.Combine(_save, "Tuning_0001_20260101000000", "Data");
        var livery = Path.Combine(_save, "Livery_0001_20260101000000", "C_livery");
        File.WriteAllBytes(tuning, [7, 7, 7, 7]);
        File.WriteAllBytes(livery, [6, 6, 6]);

        var log = new List<string>();
        RestoreResult result;
        using (new FileStream(livery, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = _service.Restore(_profile, log.Add);
        }

        Assert.Equal(RestoreOutcome.RolledBack, result.Outcome);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
        Assert.Contains(log, m => m.Contains("正在回滚", StringComparison.Ordinal));

        // 恢复前的现场必须原样保留
        Assert.Equal(new byte[] { 7, 7, 7, 7 }, File.ReadAllBytes(tuning));
        Assert.Equal(new byte[] { 6, 6, 6 }, File.ReadAllBytes(livery));
        Assert.Empty(Directory.GetDirectories(_root, ".fh6restore-*"));
    }

    [Fact]
    public void RestoreLeavesTargetUntouchedWhenArchiveContentIsCorrupted()
    {
        var summary = _service.Create(_profile);

        using (var zip = ZipFile.Open(summary.ArchivePath, ZipArchiveMode.Update))
        {
            var name = "u_test/1/ContainersRoot/Tuning_0001_20260101000000/Data";
            zip.GetEntry(name)!.Delete();
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(new byte[] { 9, 9, 9, 9 }); // 同样 4 字节：结构校验通过，暂存哈希校验失败
        }

        var tuning = Path.Combine(_save, "Tuning_0001_20260101000000", "Data");
        var before = File.ReadAllBytes(tuning);

        Assert.Throws<InvalidDataException>(() => _service.Restore(_profile));
        Assert.Equal(before, File.ReadAllBytes(tuning));
        Assert.Empty(Directory.GetDirectories(_root, ".fh6restore-*"));
    }

    [Fact]
    public void CleanupStaleRestoreArtifactsKeepsRollbackRescueData()
    {
        var parent = Path.Combine(_root, "cleanup");
        var staging = Path.Combine(parent, ".fh6restore-abc123.staging");
        var rollback = Path.Combine(parent, ".fh6restore-abc123.rollback");
        Directory.CreateDirectory(staging);
        Directory.CreateDirectory(Path.Combine(rollback, "deleted"));
        File.WriteAllText(Path.Combine(rollback, "deleted", "rescue.bin"), "old data");
        Directory.SetLastWriteTimeUtc(staging, DateTime.UtcNow.AddHours(-2));
        Directory.SetLastWriteTimeUtc(rollback, DateTime.UtcNow.AddHours(-2));

        var removed = BackupService.CleanupStaleRestoreArtifacts(parent, TimeSpan.FromHours(1));

        Assert.Equal(1, removed);
        Assert.False(Directory.Exists(staging));
        Assert.True(File.Exists(Path.Combine(rollback, "deleted", "rescue.bin")));
    }

    [Fact]
    public void RestoreHandlesTrailingSlashInContainersRoot()
    {
        _service.Create(_profile);
        var withSlash = _profile with
        {
            Location = _profile.Location with
            {
                ContainersRoot = _save + Path.DirectorySeparatorChar,
            },
        };

        File.WriteAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data"), [0, 0, 0, 0]);

        var result = _service.Restore(withSlash);

        Assert.Equal(RestoreOutcome.Success, result.Outcome);
        Assert.Equal(new byte[] { 1, 2, 3, 4 },
            File.ReadAllBytes(Path.Combine(_save, "Tuning_0001_20260101000000", "Data")));
        Assert.Empty(Directory.GetDirectories(_save, ".fh6restore-*"));
        Assert.Empty(Directory.GetDirectories(_root, ".fh6restore-*"));
    }

    [Fact]
    public void RestoreDoesNotTraverseDirectoryJunction()
    {
        _service.Create(_profile);

        var externalDir = Path.Combine(_root, "external_secret");
        Directory.CreateDirectory(externalDir);
        var sentinel = Path.Combine(externalDir, "sentinel.txt");
        File.WriteAllText(sentinel, "DO_NOT_DELETE");

        var junctionPath = Path.Combine(_save, "LinkedFolder");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{externalDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using (var proc = System.Diagnostics.Process.Start(psi)!)
        {
            proc.WaitForExit(5000);
            Assert.Equal(0, proc.ExitCode);
        }

        try
        {
            // Create 不打包外部哨兵文件
            var secondBackup = _service.Create(_profile with { Key = "u_junction_check" });
            Assert.DoesNotContain(secondBackup.Manifest.Files, f => f.Path.Contains("sentinel.txt", StringComparison.OrdinalIgnoreCase));

            // Restore 检测到 Junction 时安全拒绝/回滚，绝不删除或移走外部哨兵文件
            var result = _service.Restore(_profile);
            Assert.NotEqual(RestoreOutcome.Success, result.Outcome);
            Assert.True(File.Exists(sentinel));
            Assert.Equal("DO_NOT_DELETE", File.ReadAllText(sentinel));
        }
        finally
        {
            try { Directory.Delete(junctionPath); } catch { }
        }
    }

    [Fact]
    public void SecondRestoreAfterRollbackFailedPreservesOriginalPreRestore()
    {
        _service.Create(_profile);

        var origPreRestorePath = _service.ArchivePath("u_test.prerestore");
        File.WriteAllBytes(origPreRestorePath, [0x50, 0x4B, 0xAA, 0xBB]);
        var originalBytes = File.ReadAllBytes(origPreRestorePath);

        // 模拟前一次恢复回滚失败遗留的 .rollback 救援目录
        var leftoverRollback = Path.Combine(_root, ".fh6restore-deadbeef.rollback");
        Directory.CreateDirectory(leftoverRollback);

        var result = _service.Restore(_profile);

        Assert.Equal(RestoreOutcome.Success, result.Outcome);
        Assert.Equal(originalBytes, File.ReadAllBytes(origPreRestorePath));
        Assert.NotEqual(origPreRestorePath, result.PreRestoreArchive);
        Assert.True(File.Exists(result.PreRestoreArchive));
    }

    [Fact]
    public void RestoreRejectsContainersRootWhenItselfIsDirectoryJunction()
    {
        _service.Create(_profile);

        var externalDir = Path.Combine(_root, "external_root_target");
        Directory.CreateDirectory(externalDir);
        var sentinel = Path.Combine(externalDir, "precious.txt");
        File.WriteAllText(sentinel, "UNTOUCHED");

        var junctionRoot = Path.Combine(_root, "junction_containers_root");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionRoot}\" \"{externalDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using (var proc = System.Diagnostics.Process.Start(psi)!)
        {
            proc.WaitForExit(5000);
            Assert.Equal(0, proc.ExitCode);
        }

        try
        {
            var junctionProfile = _profile with
            {
                Location = _profile.Location with { ContainersRoot = junctionRoot },
            };

            var ex = Assert.Throws<InvalidOperationException>(() => _service.Restore(junctionProfile));
            Assert.Contains("ReparsePoint", ex.Message);
            Assert.True(File.Exists(sentinel));
            Assert.Equal("UNTOUCHED", File.ReadAllText(sentinel));
        }
        finally
        {
            try { Directory.Delete(junctionRoot, recursive: false); } catch { }
        }
    }

    [Fact]
    public void CreateBlocksWhenGameIsRunningUnlessExplicitlyAllowed()
    {
        var guarded = new BackupService(Path.Combine(_root, "backups_running"), isGameRunning: () => true);

        var ex = Assert.Throws<InvalidOperationException>(() => guarded.Create(_profile));
        Assert.Contains("游戏正在运行", ex.Message);

        // 显式 allowWhileRunning: true 兼容测试/用户强制确认场景
        var summary = guarded.Create(_profile, allowWhileRunning: true);
        Assert.True(File.Exists(summary.ArchivePath));
    }

    [Fact]
    public void CreateSkipsOversizedTopLevelJsonFiles()
    {
        Directory.CreateDirectory(_profile.Location.PgsUserRoot);
        var normalJson = Path.Combine(_profile.Location.PgsUserRoot, "small.json");
        var hugeJson = Path.Combine(_profile.Location.PgsUserRoot, "huge.json");
        File.WriteAllText(normalJson, "{\"ok\":true}");
        using (var fs = File.Create(hugeJson))
            fs.SetLength(5L * 1024 * 1024); // > 4 MB

        var summary = _service.Create(_profile);
        using var zip = ZipFile.OpenRead(summary.ArchivePath);
        Assert.NotNull(zip.GetEntry("u_test/small.json"));
        Assert.Null(zip.GetEntry("u_test/huge.json"));
    }

    [Fact]
    public void RestoreRollsBackEvenWhenProgressCallbackThrowsDuringFailure()
    {
        _service.Create(_profile);

        var existingFile = Directory.EnumerateFiles(_save, "*", SearchOption.AllDirectories).First();
        var sentinelContent = "before-failed-restore-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(existingFile, sentinelContent);

        // 以 FileShare.Read 打开文件：允许 pre-restore 快照读取，但阻止 ApplyStaged 移动覆盖从而触发回滚
        RestoreResult result;
        using (new FileStream(existingFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = _service.Restore(_profile, progress: _ => throw new InvalidOperationException("UI closed"));
        }

        Assert.Equal(RestoreOutcome.RolledBack, result.Outcome);
        Assert.Equal(sentinelContent, File.ReadAllText(existingFile));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
