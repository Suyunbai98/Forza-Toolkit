using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class BackupValidationTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6val_" + Guid.NewGuid().ToString("N"));
    private readonly string _save;
    private readonly BackupService _service;
    private readonly SaveProfile _profile;

    public BackupValidationTests()
    {
        _save = Path.Combine(_root, "save");
        Directory.CreateDirectory(_save);

        _profile = new SaveProfile
        {
            Key = "u_test",
            AccountId = "acct",
            DisplayName = "test",
            Location = new SaveLocation
            {
                ContainersRoot = _save,
                PgsUserRoot = Path.Combine(_root, "pgs"),
                CurrentLink = _save,
                VersionFolder = "1",
                SaveVersion = "guid-1",
            },
            ContainerCount = 0,
            TotalBytes = 0,
            LastModified = DateTimeOffset.Now,
            GameRunning = false,
        };
        _service = new BackupService(Path.Combine(_root, "backups"));
    }

    private string Prefix => $"{_profile.Key}/{_profile.Location.VersionFolder}/{BackupService.SaveFolder}/";

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static BackupFileEntry Entry(string path, byte[] bytes) => new(path, bytes.Length, Sha(bytes));

    private BackupManifest RawManifest(params BackupFileEntry[] entries) => new(
        BackupService.Schema, _profile.Key, _profile.AccountId, _profile.Location.SaveVersion,
        _profile.Location.VersionFolder, entries.Length, entries.Sum(e => e.Bytes),
        DateTimeOffset.Now, BackupValidation.ComputeFingerprint(entries), entries);

    private string WriteArchive(
        BackupManifest manifest,
        IEnumerable<(string Name, byte[] Bytes)> entries,
        params string[] directories)
    {
        var path = _service.ArchivePath(_profile.Key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Write(zip, BackupService.ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
        Write(zip, BackupService.RestoreReadmeName, Encoding.UTF8.GetBytes("readme"));
        foreach (var dir in directories) zip.CreateEntry(dir);
        foreach (var (name, bytes) in entries) Write(zip, name, bytes);
        return path;
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static void AssertContains(string fragment, IEnumerable<string> errors) =>
        Assert.Contains(errors, e => e.Contains(fragment, StringComparison.Ordinal));

    // ── 正常路径 ──────────────────────────────────────────────

    [Fact]
    public void ValidArchivePassesValidationAndRestores()
    {
        var data = new byte[] { 1, 2, 3, 4 };
        var manifest = RawManifest(Entry("Tuning_1/Data", data));
        var path = WriteArchive(manifest, [(Prefix + "Tuning_1/Data", data)], Prefix, $"{Prefix}Tuning_1/");

        using (var zip = ZipFile.OpenRead(path))
            Assert.Empty(BackupValidation.ValidateForRestore(_profile, manifest, zip));

        var result = _service.Restore(_profile);
        Assert.Equal(1, result.Verified);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_save, "Tuning_1", "Data")));
    }

    // ── 清单结构 ──────────────────────────────────────────────

    [Fact]
    public void RejectsUnsupportedSchema()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { Schema = "other/1" };
        AssertContains("schema", BackupValidation.ValidateManifest(manifest));
    }

    [Fact]
    public void RejectsIllegalProfileKeyAndVersionFolder()
    {
        var manifest = RawManifest(Entry("a.bin", [1]));
        AssertContains("ProfileKey", BackupValidation.ValidateManifest(manifest with { ProfileKey = "../x" }));
        AssertContains("VersionFolder", BackupValidation.ValidateManifest(manifest with { VersionFolder = "a/b" }));
    }

    [Fact]
    public void RejectsFileCountMismatch()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { FileCount = 2 };
        AssertContains("文件数", BackupValidation.ValidateManifest(manifest));
    }

    [Fact]
    public void RejectsTotalBytesMismatch()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { TotalBytes = 99 };
        AssertContains("总大小", BackupValidation.ValidateManifest(manifest));
    }

    [Fact]
    public void RejectsBadSha256Format()
    {
        var manifest = RawManifest(new BackupFileEntry("a.bin", 1, "not-a-hash"));
        AssertContains("SHA-256", BackupValidation.ValidateManifest(manifest));
    }

    [Fact]
    public void RejectsFingerprintMismatch()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { Fingerprint = new string('0', 32) };
        AssertContains("指纹", BackupValidation.ValidateManifest(manifest));
    }

    [Fact]
    public void RejectsDuplicateNormalizedPaths()
    {
        var manifest = RawManifest(
            new BackupFileEntry("dir/a.bin", 1, Sha([1])),
            new BackupFileEntry("DIR\\A.BIN", 1, Sha([1])));
        AssertContains("重复", BackupValidation.ValidateManifest(manifest));
    }

    [Fact]
    public void RejectsNullFilesList()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { Files = null! };
        AssertContains("文件列表", BackupValidation.ValidateManifest(manifest));
    }

    // ── 路径规则 ──────────────────────────────────────────────

    [Theory]
    [InlineData("../evil.bin")]
    [InlineData("..\\evil.bin")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share\\x")]
    [InlineData("C:\\Windows\\x.bin")]
    [InlineData("c:rel")]
    [InlineData("a//b")]
    [InlineData("./a")]
    [InlineData("a/./b")]
    [InlineData("a/../../b")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a:b")]
    [InlineData("a|b")]
    [InlineData("a?b")]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("a/b.")]
    [InlineData("a/b ")]
    [InlineData("a\u0001b")]
    public void RejectsUnsafePaths(string path)
    {
        Assert.False(BackupValidation.TryNormalizeRelativePath(path, out _, out _));
    }

    [Fact]
    public void NormalizesSeparatorsAndKeepsRelativePath()
    {
        Assert.True(BackupValidation.TryNormalizeRelativePath("dir\\sub/file.bin", out var normalized, out _));
        Assert.Equal("dir/sub/file.bin", normalized);
    }

    [Fact]
    public void ResolveTargetRejectsEscape()
    {
        Assert.Throws<InvalidDataException>(() => BackupValidation.ResolveTarget(_save, "../outside.bin"));
        Assert.Throws<InvalidDataException>(() => BackupValidation.ResolveTarget(_save, "C:\\outside.bin"));
    }

    [Fact]
    public void ResolveTargetStaysUnderRoot()
    {
        var path = BackupValidation.ResolveTarget(_save, "dir/file.bin");
        Assert.StartsWith(Path.GetFullPath(_save) + Path.DirectorySeparatorChar, path, StringComparison.OrdinalIgnoreCase);
    }

    // ── ZIP 与清单对应 ────────────────────────────────────────

    [Fact]
    public void RejectsUndeclaredZipEntry()
    {
        var data = new byte[] { 1 };
        var manifest = RawManifest(Entry("Tuning_1/Data", data));
        var path = WriteArchive(manifest, [(Prefix + "Tuning_1/Data", data), (Prefix + "evil.bin", [9])]);

        using var zip = ZipFile.OpenRead(path);
        AssertContains("未声明", BackupValidation.ValidateZipEntries(zip, manifest));
    }

    [Fact]
    public void RejectsMissingZipEntry()
    {
        var manifest = RawManifest(Entry("Tuning_1/Data", [1]));
        var path = WriteArchive(manifest, []);

        using var zip = ZipFile.OpenRead(path);
        AssertContains("缺少", BackupValidation.ValidateZipEntries(zip, manifest));
    }

    [Fact]
    public void RejectsDuplicateZipEntries()
    {
        var data = new byte[] { 1 };
        var manifest = RawManifest(Entry("Tuning_1/Data", data));
        var name = Prefix + "Tuning_1/Data";
        var path = WriteArchive(manifest, [(name, data), (name, data)]);

        using var zip = ZipFile.OpenRead(path);
        AssertContains("重复条目", BackupValidation.ValidateZipEntries(zip, manifest));
    }

    [Fact]
    public void RejectsZipEntrySizeMismatch()
    {
        var manifest = RawManifest(new BackupFileEntry("Tuning_1/Data", 4, Sha([1, 2, 3, 4])));
        var path = WriteArchive(manifest, [(Prefix + "Tuning_1/Data", [1, 2])]);

        using var zip = ZipFile.OpenRead(path);
        AssertContains("大小", BackupValidation.ValidateZipEntries(zip, manifest));
    }

    [Fact]
    public void RejectsBackslashZipEntry()
    {
        var data = new byte[] { 1 };
        var manifest = RawManifest(Entry("Tuning_1/Data", data));
        var path = WriteArchive(manifest, [("u_test\\1\\ContainersRoot\\Tuning_1\\Data", data)]);

        using var zip = ZipFile.OpenRead(path);
        AssertContains("分隔符", BackupValidation.ValidateZipEntries(zip, manifest));
    }

    // ── 目标关联 ──────────────────────────────────────────────

    [Fact]
    public void RejectsProfileMismatch()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { ProfileKey = "u_other" };
        AssertContains("另一个存档配置", BackupValidation.ValidateTarget(_profile, manifest));
    }

    [Fact]
    public void RejectsAccountMismatch()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { AccountId = "other" };
        AssertContains("另一个账号", BackupValidation.ValidateTarget(_profile, manifest));
    }

    [Fact]
    public void RejectsSaveVersionMismatch()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { SaveVersion = "guid-2" };
        AssertContains("版本", BackupValidation.ValidateTarget(_profile, manifest));
    }

    [Fact]
    public void RejectsVersionFolderMismatchWhenVersionUnknown()
    {
        var manifest = RawManifest(Entry("a.bin", [1])) with { SaveVersion = null, VersionFolder = "9" };
        AssertContains("版本", BackupValidation.ValidateTarget(_profile, manifest));
    }

    // ── 恢复阻断与校验入口 ────────────────────────────────────

    [Fact]
    public void RestoreBlocksTraversalBeforeWriting()
    {
        var manifest = RawManifest(Entry("../pwned.bin", [1]));
        WriteArchive(manifest, [("u_test/1/ContainersRoot/../pwned.bin", [1])]);

        var error = Assert.Throws<InvalidDataException>(() => _service.Restore(_profile));
        Assert.Contains("校验未通过", error.Message);
        Assert.False(File.Exists(Path.Combine(_root, "pwned.bin")));
        Assert.False(Directory.Exists(_save) && Directory.EnumerateFiles(_save, "*", SearchOption.AllDirectories).Any());
    }

    [Fact]
    public void RestoreBlocksAccountMismatchArchive()
    {
        var data = new byte[] { 1 };
        var manifest = RawManifest(Entry("Tuning_1/Data", data)) with { AccountId = "other" };
        WriteArchive(manifest, [(Prefix + "Tuning_1/Data", data)]);

        var error = Assert.Throws<InvalidDataException>(() => _service.Restore(_profile));
        Assert.Contains("另一个账号", error.Message);
    }

    [Fact]
    public void VerifyReportsStructuralErrors()
    {
        var data = new byte[] { 1 };
        var manifest = RawManifest(Entry("Tuning_1/Data", data));
        WriteArchive(manifest, [(Prefix + "Tuning_1/Data", data), (Prefix + "extra.bin", [7])]);

        var result = _service.Verify(_profile.Key);
        Assert.False(result.Ok);
        Assert.NotEmpty(result.Errors);
        Assert.Contains(result.Errors, e => e.Contains("未声明", StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
