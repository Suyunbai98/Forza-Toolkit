using System.IO.Compression;
using System.Text;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class LiveryImportTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6imp_" + Guid.NewGuid().ToString("N"));

    private static byte[] BuildPayload(int car)
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("vlrc"));
        ms.Write(BitConverter.GetBytes(2u));
        ms.Write(BitConverter.GetBytes(1u));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(BitConverter.GetBytes((uint)car));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(new byte[2]);

        ms.Write(Encoding.ASCII.GetBytes("yrvl"));
        ms.Write(BitConverter.GetBytes(4));
        ms.Write(new byte[4]);
        return ms.ToArray();
    }

    private static byte[] BuildHeader(string title, string author)
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));
        void Str(string s) { U32((uint)s.Length); ms.Write(Encoding.Unicode.GetBytes(s)); }

        U32(7);
        Str(title);
        U32(0);
        U16(2026); U16(1); U16(0); U16(2); U16(3); U16(4); U16(0); U16(0);
        U32(1);
        ms.Write(new byte[6]);
        U16(9);
        Str(author);
        ms.Write(new byte[8]);
        return ms.ToArray();
    }

    private string BuildZip(string folder, int car, params (string Name, byte[] Bytes, bool Symlink)[] extra)
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "package.zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        Add(archive, folder + "/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(car)));
        Add(archive, folder + "/header", BuildHeader("Test Livery", "Tester"));
        Add(archive, folder + "/bigThumb.webp", [1, 2, 3]);
        foreach (var (name, bytes, symlink) in extra) Add(archive, name, bytes, symlink);
        return zip;
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    private string BuildStreamingZip(string folder, int car)
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "streaming.zip");

        using (var file = File.Create(zip))
        using (var archive = new ZipArchive(new NonSeekableStream(file), ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, folder + "/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(car)));
            Add(archive, folder + "/header", BuildHeader("Test Livery", "Tester"));
            Add(archive, folder + "/bigThumb.webp", [1, 2, 3]);
        }

        return zip;
    }

    private static void Add(ZipArchive archive, string name, byte[] bytes, bool symlink = false)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        if (symlink) entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16)); // Unix mode 0120777
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static SaveLocation Location(string root) => new()
    {
        ContainersRoot = root,
        PgsUserRoot = root,
        CurrentLink = root,
        VersionFolder = "1",
    };

    [Fact]
    public void ReadRejectsPreviewEntryOverByteLimit()
    {
        var name = "Livery_0123_20260102030405";
        var zip = BuildZip(name, 123, ($"{name}/big.png", new byte[2048], false));

        var read = LiveryArchive.Read(zip, limits: new LiveryArchiveLimits(MaxEntryBytes: 1024));

        Assert.Empty(read.Packages);
        Assert.Contains("超过大小上限", Assert.Single(read.Errors));
    }

    [Fact]
    public void ReadRejectsCumulativePreviewBytesDuringRead()
    {
        var name = "Livery_0123_20260102030405";
        var zip = BuildZip(name, 123);

        var read = LiveryArchive.Read(zip, limits: new LiveryArchiveLimits(MaxTotalBytes: 10));

        Assert.Empty(read.Packages);
        Assert.Contains("超过大小上限 10", Assert.Single(read.Errors));
    }

    [Fact]
    public void ImportRejectsEntryOverByteLimitAndCleansStaging()
    {
        var name = "Livery_0123_20260102030405";
        var zip = BuildZip(name, 123, ($"{name}/big.bin", new byte[2048], false));
        var package = LiveryArchive.Read(zip).Packages.Single();

        var root = Path.Combine(_root, "save");
        Directory.CreateDirectory(root);

        var ex = Assert.Throws<InvalidDataException>(() =>
            LiveryArchive.Import(package, Location(root), limits: new LiveryArchiveLimits(MaxEntryBytes: 1024)));

        Assert.Contains("超过大小上限", ex.Message);
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.ImportSuffix + "*"));
        Assert.False(Directory.Exists(Path.Combine(root, name)));
    }

    [Fact]
    public void ImportRejectsCumulativeBytesOverLimit()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildZip(name, 123)).Packages.Single();
        var root = Path.Combine(_root, "save");
        Directory.CreateDirectory(root);

        var ex = Assert.Throws<InvalidDataException>(() =>
            LiveryArchive.Import(package, Location(root), limits: new LiveryArchiveLimits(MaxTotalBytes: 10)));

        Assert.Contains("超过大小上限", ex.Message);
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.ImportSuffix + "*"));
        Assert.False(Directory.Exists(Path.Combine(root, name)));
    }

    [Fact]
    public void ImportAcceptsZipWithDataDescriptorEntries()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildStreamingZip(name, 123)).Packages.Single();

        // 流式 ZIP 的本地头 Size 为 0，读取后应按实际字节数记录。
        var thumb = Assert.Single(package.Files, f => f.RelativePath == "bigThumb.webp");
        Assert.Equal(3, thumb.Bytes);

        var root = Path.Combine(_root, "save");
        var result = LiveryArchive.Import(package, Location(root));

        Assert.Equal(3, result.FilesWritten);
        Assert.True(File.Exists(Path.Combine(root, name, "C_livery")));
        Assert.True(File.Exists(Path.Combine(root, name, "bigThumb.webp")));
    }

    [Fact]
    public void ImportReplacesExistingContainerAndCleansArtifacts()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildZip(name, 123)).Packages.Single();

        var root = Path.Combine(_root, "save");
        var target = Path.Combine(root, name);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "old-only.txt"), "old");

        var staleTemp = target + LiveryArchive.ImportSuffix + "oldtmp";
        Directory.CreateDirectory(staleTemp);
        Directory.SetLastWriteTimeUtc(staleTemp, DateTime.UtcNow.AddHours(-2));

        var result = LiveryArchive.Import(package, Location(root));

        Assert.True(Directory.Exists(target));
        Assert.False(File.Exists(Path.Combine(target, "old-only.txt")));
        Assert.True(File.Exists(Path.Combine(target, "C_livery")));
        Assert.False(Directory.Exists(staleTemp));
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.ImportSuffix + "*"));
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.BackupSuffix + "*"));
        Assert.Equal(3, result.FilesWritten);
    }

    [Fact]
    public void ImportRefusesExistingWhenOverwriteDisabled()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildZip(name, 123)).Packages.Single();
        var root = Path.Combine(_root, "save");
        Directory.CreateDirectory(Path.Combine(root, name));

        Assert.Throws<InvalidOperationException>(() => LiveryArchive.Import(package, Location(root), overwrite: false));
        Assert.True(Directory.Exists(Path.Combine(root, name)));
    }

    [Fact]
    public void ReplaceDirectoryRollsBackWhenNewDirectoryMissing()
    {
        var root = Path.Combine(_root, "save");
        var target = Path.Combine(root, "Livery_0123_20260102030405");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");

        var missingTemp = Path.Combine(root, "missing-temp");
        var error = Assert.Throws<IOException>(() => LiveryArchive.ReplaceDirectory(missingTemp, target, true));

        Assert.Contains("已恢复原目录", error.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "keep.txt")));
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.BackupSuffix + "*"));
    }

    [Fact]
    public void ReplaceDirectoryWithoutOldTargetReportsFailureOnly()
    {
        var root = Path.Combine(_root, "save");
        Directory.CreateDirectory(root);
        var target = Path.Combine(root, "Livery_0123_20260102030405");
        var missingTemp = Path.Combine(root, "missing-temp");

        var error = Assert.Throws<IOException>(() => LiveryArchive.ReplaceDirectory(missingTemp, target, false));

        Assert.Contains("写入涂装目录失败", error.Message);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void CleanupRemovesStaleTempAndSupersededBackupOnly()
    {
        var root = Path.Combine(_root, "save");
        Directory.CreateDirectory(root);
        var real = Path.Combine(root, "Livery_0001_20260101000000");
        Directory.CreateDirectory(real);

        var staleTemp = Path.Combine(root, "Livery_0001_20260101000000" + LiveryArchive.ImportSuffix + "aaaaaa");
        var staleBackup = Path.Combine(root, "Livery_0001_20260101000000" + LiveryArchive.BackupSuffix + "bbbbbb");
        var orphanBackup = Path.Combine(root, "Livery_0002_20260101000000" + LiveryArchive.BackupSuffix + "cccccc");
        var freshTemp = Path.Combine(root, "Livery_0003_20260101000000" + LiveryArchive.ImportSuffix + "dddddd");

        foreach (var dir in new[] { staleTemp, staleBackup, orphanBackup, freshTemp })
            Directory.CreateDirectory(dir);

        var old = DateTime.UtcNow.AddHours(-2);
        foreach (var dir in new[] { staleTemp, staleBackup, orphanBackup })
            Directory.SetLastWriteTimeUtc(dir, old);

        var removed = LiveryArchive.CleanupStaleArtifacts(root, TimeSpan.FromHours(1));

        Assert.Equal(2, removed);
        Assert.False(Directory.Exists(staleTemp));
        Assert.False(Directory.Exists(staleBackup));
        Assert.True(Directory.Exists(orphanBackup));
        Assert.True(Directory.Exists(freshTemp));
        Assert.True(Directory.Exists(real));
    }

    [Fact]
    public void ResolveUnderRejectsSiblingWithSamePrefix()
    {
        var root = Path.Combine(_root, "root");
        Directory.CreateDirectory(root);

        // Temp 与 TempOther 同前缀，字符串 StartsWith 会误判；相对路径检查必须拒绝。
        Assert.Throws<InvalidOperationException>(() => LiveryArchive.ResolveUnder(root, "../rootOther/file.bin"));
        Assert.Throws<InvalidOperationException>(() => LiveryArchive.ResolveUnder(root, "sub/../../outside.bin"));

        var inside = LiveryArchive.ResolveUnder(root, "sub/file.bin");
        var prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        Assert.StartsWith(prefix, inside, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReadRejectsDotDotEntryDuringPreview()
    {
        var name = "Livery_0123_20260102030405";
        var zip = BuildZip(name, 123, ($"{name}/../evil.txt", [1], false));

        var read = LiveryArchive.Read(zip);

        Assert.Empty(read.Packages);
        Assert.Contains("..", Assert.Single(read.Errors));
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
    }

    [Fact]
    public void ReadRejectsAbsoluteEntryPathDuringPreview()
    {
        var name = "Livery_0123_20260102030405";
        var zip = BuildZip(name, 123, ("C:/evil.txt", [1], false));

        var read = LiveryArchive.Read(zip);

        Assert.Empty(read.Packages);
        Assert.Contains("绝对路径", Assert.Single(read.Errors));
    }

    [Fact]
    public void ReadRejectsSymlinkEntryDuringPreview()
    {
        var name = "Livery_0123_20260102030405";
        var zip = BuildZip(name, 123, ($"{name}/link", "outside-target"u8.ToArray(), true));

        var read = LiveryArchive.Read(zip);

        Assert.Empty(read.Packages);
        Assert.Contains("符号链接", Assert.Single(read.Errors));
    }

    [Fact]
    public void ImportRefusesWhileGameRunningAndAllowsExplicitBypass()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildZip(name, 123)).Packages.Single();
        var root = Path.Combine(_root, "save");

        var error = Assert.Throws<InvalidOperationException>(
            () => LiveryArchive.Import(package, Location(root), gameRunningProbe: () => true));
        Assert.Contains("游戏正在运行", error.Message);
        Assert.False(Directory.Exists(Path.Combine(root, name)));

        var result = LiveryArchive.Import(package, Location(root), allowWhileGameRunning: true,
            gameRunningProbe: () => true);
        Assert.Equal(3, result.FilesWritten);
        Assert.True(File.Exists(Path.Combine(root, name, "C_livery")));
    }

    [Fact]
    public void ImportRechecksGameRunningBeforeReplaceAndCleansStaging()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildZip(name, 123)).Packages.Single();
        var root = Path.Combine(_root, "save");
        var calls = 0;

        Assert.Throws<InvalidOperationException>(
            () => LiveryArchive.Import(package, Location(root), gameRunningProbe: () => ++calls >= 2));

        Assert.Equal(2, calls);
        Assert.False(Directory.Exists(Path.Combine(root, name)));
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.ImportSuffix + "*"));
    }

    [Fact]
    public void ImportAcceptsContainersRootWithTrailingSeparator()
    {
        var name = "Livery_0123_20260102030405";
        var package = LiveryArchive.Read(BuildZip(name, 123)).Packages.Single();
        var root = Path.Combine(_root, "save") + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);

        var result = LiveryArchive.Import(package, Location(root));

        Assert.Equal(3, result.FilesWritten);
        Assert.True(File.Exists(Path.Combine(root, name, "C_livery")));
    }

    [Fact]
    public void ImportManyEnforcesGlobalMaxTotalBytesAcrossPackages()
    {
        Directory.CreateDirectory(_root);
        var zip = Path.Combine(_root, "multi.zip");
        var folderA = "Livery_0101_20260102030405";
        var folderB = "Livery_0102_20260102030406";
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Add(archive, folderA + "/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(101)));
            Add(archive, folderA + "/header", BuildHeader("A", "Tester"));
            Add(archive, folderA + "/bigThumb.webp", new byte[600]);
            Add(archive, folderB + "/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(102)));
            Add(archive, folderB + "/header", BuildHeader("B", "Tester"));
            Add(archive, folderB + "/bigThumb.webp", new byte[600]);
        }

        var packages = LiveryArchive.Read(zip).Packages;
        Assert.Equal(2, packages.Count);

        var root = Path.Combine(_root, "save");
        Directory.CreateDirectory(root);

        // 单个包均低于 1000 字节，但两包合计超过 1000 字节
        var batch = LiveryArchive.ImportMany(packages, Location(root),
            limits: new LiveryArchiveLimits(MaxEntryBytes: 1000, MaxTotalBytes: 1000));

        Assert.NotEmpty(batch.Failed);
        Assert.Contains(batch.Failed, f => f.Message.Contains("超过", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
