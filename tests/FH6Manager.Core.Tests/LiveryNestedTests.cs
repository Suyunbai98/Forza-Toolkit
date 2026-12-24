using System.IO.Compression;
using System.Text;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class LiveryNestedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6nest_" + Guid.NewGuid().ToString("N"));
    private const string Folder = "Livery_0123_20260102030405";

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

    private static byte[] BuildHeader(string title = "Nested Livery", string author = "Tester")
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));
        void Str(string s) { U32((uint)s.Length); ms.Write(Encoding.Unicode.GetBytes(s)); }
        U32(7); Str(title); U32(0);
        U16(2026); U16(1); U16(0); U16(2); U16(3); U16(4); U16(0); U16(0);
        U32(1); ms.Write(new byte[6]); U16(9); Str(author); ms.Write(new byte[8]);
        return ms.ToArray();
    }

    private static void Add(ZipArchive archive, string name, byte[] bytes, bool symlink = false)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        if (symlink) entry.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
        using var stream = entry.Open();
        stream.Write(bytes);
    }

    private static byte[] ZipBytes(params (string Name, byte[] Bytes)[] entries) => ZipBytes(entries, []);

    private static byte[] ZipBytes((string Name, byte[] Bytes)[] entries, (string Name, bool Symlink)[] links)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries) Add(archive, name, bytes);
            foreach (var (name, _) in links) Add(archive, name, Encoding.ASCII.GetBytes("/etc/passwd"), symlink: true);
        }
        return ms.ToArray();
    }

    private static byte[] SevenZipBytes(params (string Name, byte[] Bytes)[] entries)
    {
        using var ms = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(ms, ArchiveType.SevenZip, new SevenZipWriterOptions(CompressionType.LZMA2)))
        {
            foreach (var (name, bytes) in entries)
            using (var stream = new MemoryStream(bytes))
                writer.Write(name, stream);
        }
        return ms.ToArray();
    }

    private static byte[] LiveryZip(string prefix = "", int car = 123)
    {
        var p = prefix.Length == 0 ? "" : prefix.TrimEnd('/') + "/";
        return ZipBytes(
            ($"{p}{Folder}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(car))),
            ($"{p}{Folder}/header", BuildHeader()),
            ($"{p}{Folder}/bigThumb.webp", [1, 2, 3]));
    }

    private static SaveLocation Location(string root) => new()
    {
        ContainersRoot = root, PgsUserRoot = root, CurrentLink = root, VersionFolder = "1",
    };

    private LiveryReadResult ReadBytes(byte[] bytes, LiveryArchiveLimits? limits = null)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "probe-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, bytes);
        return LiveryArchive.Read(path, limits);
    }

    [Fact]
    public void ReadFindsLiveryUnderArbitraryOuterDirectoriesAndIgnoresGarbage()
    {
        var zip = Path.Combine(_root, "outer.zip");
        Directory.CreateDirectory(_root);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Add(archive, $"合集/法拉利/F40涂装/{Folder}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(123)));
            Add(archive, $"合集/法拉利/F40涂装/{Folder}/header", BuildHeader());
            Add(archive, $"合集/法拉利/F40涂装/{Folder}/bigThumb.webp", [1, 2, 3]);
            Add(archive, "__MACOSX/合集/._C_livery", [0]);
            Add(archive, "合集/.DS_Store", [0]);
            Add(archive, $"合集/法拉利/F40涂装/{Folder}/Thumbs.db", [0]);
            Add(archive, "desktop.ini", [0]);
        }

        var read = LiveryArchive.Read(zip);

        Assert.Empty(read.Errors);
        var pkg = Assert.Single(read.Packages);
        Assert.Equal(Folder, pkg.FolderName);
        Assert.Equal($"合集/法拉利/F40涂装/{Folder}", pkg.EntryPrefix);
        Assert.Empty(pkg.NestedArchiveChain);
        Assert.Equal(3, pkg.Files.Count); // 垃圾文件不计入清单
        Assert.DoesNotContain(pkg.Files, f => f.RelativePath.Contains("DS_Store") || f.RelativePath.EndsWith("Thumbs.db"));

        var root = Path.Combine(_root, "save");
        var result = LiveryArchive.Import(pkg, Location(root));
        Assert.Equal(3, result.FilesWritten);
        Assert.True(File.Exists(Path.Combine(root, Folder, "C_livery")));
        Assert.False(Directory.Exists(Path.Combine(root, "合集")));
    }

    [Fact]
    public void ReadReportsScatteredTopLevelFilesWithClearError()
    {
        var zip = Path.Combine(_root, "scattered.zip");
        Directory.CreateDirectory(_root);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Add(archive, "C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(123)));
            Add(archive, "header", BuildHeader());
        }

        var read = LiveryArchive.Read(zip);

        Assert.Empty(read.Packages);
        var error = Assert.Single(read.Errors);
        Assert.Contains("散落涂装文件，缺少 Livery_四位数编号_时间戳 父目录", error);
    }

    [Fact]
    public void ReadsAndImportsZipWithinZip()
    {
        var inner = ZipBytes(($"{Folder}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(123))),
            ($"{Folder}/header", BuildHeader()), ($"{Folder}/bigThumb.webp", [1, 2, 3]));
        var outer = Path.Combine(_root, "collection.zip");
        Directory.CreateDirectory(_root);
        using (var archive = ZipFile.Open(outer, ZipArchiveMode.Create))
            Add(archive, "collection/F40.zip", inner);

        var read = LiveryArchive.Read(outer);

        Assert.Empty(read.Errors);
        var pkg = Assert.Single(read.Packages);
        Assert.Equal(Folder, pkg.FolderName);
        Assert.Equal("collection/F40.zip", Assert.Single(pkg.NestedArchiveChain));
        Assert.Equal(Folder, pkg.EntryPrefix);
        Assert.Contains("F40.zip", pkg.DisplaySource);
        Assert.Contains("→", pkg.DisplaySource);

        var root = Path.Combine(_root, "save");
        var batch = LiveryArchive.ImportMany(read.Packages, Location(root));
        Assert.Empty(batch.Failed);
        var result = Assert.Single(batch.Imported);
        Assert.Equal(3, result.FilesWritten);
        Assert.True(File.Exists(Path.Combine(root, Folder, "C_livery")));
    }

    [Fact]
    public void ReadsSevenZipNestedInZipAndZipNestedInSevenZip()
    {
        var innerLivery = SevenZipBytes(($"{Folder}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(123))),
            ($"{Folder}/header", BuildHeader()), ($"{Folder}/bigThumb.webp", [1, 2, 3]));

        Directory.CreateDirectory(_root);
        var zipOuter = Path.Combine(_root, "has7z.zip");
        using (var archive = ZipFile.Open(zipOuter, ZipArchiveMode.Create))
            Add(archive, "pack.7z", innerLivery);
        var read7InZip = LiveryArchive.Read(zipOuter);
        Assert.Empty(read7InZip.Errors);
        Assert.Single(read7InZip.Packages);

        var zipInner = LiveryZip();
        var sevenOuter = Path.Combine(_root, "outer.7z");
        File.WriteAllBytes(sevenOuter, SevenZipBytes(("nested/inner.zip", zipInner)));
        var readZipIn7 = LiveryArchive.Read(sevenOuter);
        Assert.Empty(readZipIn7.Errors);
        var pkg = Assert.Single(readZipIn7.Packages);
        Assert.Equal("nested/inner.zip", Assert.Single(pkg.NestedArchiveChain));

        var root = Path.Combine(_root, "save");
        var batch = LiveryArchive.ImportMany(readZipIn7.Packages, Location(root));
        Assert.Empty(batch.Failed);
        Assert.True(File.Exists(Path.Combine(root, Folder, "C_livery")));
    }

    [Fact]
    public void NestedDepthLimitIsEnforced()
    {
        // depth=0 outer → depth=1 mid → depth=2 inner（MaxNestingDepth=1 时应拒绝）
        var inner = LiveryZip();
        var mid = ZipBytes(("inner.zip", inner));
        var outer = ZipBytes(("mid.zip", mid));

        var read = ReadBytes(outer, new LiveryArchiveLimits(MaxNestingDepth: 1));

        Assert.Empty(read.Packages);
        Assert.Contains(read.Errors, e => e.Contains("嵌套层级超过上限（1 层）"));
    }

    [Fact]
    public void NestedArchiveCountLimitIsEnforced()
    {
        var outer = ZipBytes(("a.zip", LiveryZip(prefix: "a")), ("b.zip", LiveryZip(prefix: "b", car: 124)));

        var read = ReadBytes(outer, new LiveryArchiveLimits(MaxNestedArchives: 1));

        Assert.Single(read.Packages);
        Assert.Contains(read.Errors, e => e.Contains("嵌套压缩包数量超过上限（1 个）"));
    }

    [Fact]
    public void GlobalTotalBytesIsSharedAcrossNestingLevels()
    {
        var innerZip = LiveryZip();
        var outer = ZipBytes(("inner.zip", innerZip));
        var read = ReadBytes(outer,
            new LiveryArchiveLimits(MaxTotalBytes: innerZip.Length + 20));

        Assert.Empty(read.Packages);
        Assert.Contains(read.Errors, e => e.Contains("超过大小上限"));
    }

    [Fact]
    public void CorruptNestedArchiveDoesNotBreakSiblings()
    {
        var outer = ZipBytes(("broken.zip", Encoding.ASCII.GetBytes("not an archive")), ("good.zip", LiveryZip()));

        var read = ReadBytes(outer);

        Assert.Single(read.Packages);
        Assert.Contains(read.Errors, e => e.Contains("broken.zip"));
    }

    [Fact]
    public void NestedSymlinkAndTraversalEntriesAreRejected()
    {
        var linkInner = ZipBytes([], [($"{Folder}/link", true)]);
        var traversalInner = ZipBytes(($"{Folder}/../evil.txt", [1, 2, 3]));
        var outer = ZipBytes(("link.zip", linkInner), ("traversal.zip", traversalInner));

        var read = ReadBytes(outer);

        Assert.Empty(read.Packages);
        Assert.Contains(read.Errors, e => e.Contains("符号链接"));
        Assert.Contains(read.Errors, e => e.Contains(".."));
    }

    [Fact]
    public void SameFolderNameInDifferentSubdirectoriesIsNotOverwrittenDuringRead()
    {
        var outer = ZipBytes(("group-a/a.zip", LiveryZip(prefix: "group-a", car: 123)),
            ("group-b/b.zip", LiveryZip(prefix: "group-b", car: 124)));

        var read = ReadBytes(outer);

        Assert.Empty(read.Errors);
        Assert.Equal(2, read.Packages.Count);
        Assert.All(read.Packages, p => Assert.Equal(Folder, p.FolderName));
        Assert.Equal(2, read.Packages.Select(p => p.EntryPrefix).Distinct().Count());
        Assert.Equal(2, read.Packages.Select(p => p.CarId).Distinct().Count());
    }

    [Fact]
    public void ImportManyWritesMultiplePackagesFromOneNestedArchive()
    {
        const string folder2 = "Livery_0456_20260102030405";
        var inner = ZipBytes(
            ($"{Folder}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(123))),
            ($"{Folder}/header", BuildHeader()),
            ($"{Folder}/bigThumb.webp", [1, 2, 3]),
            ($"{folder2}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(456))),
            ($"{folder2}/header", BuildHeader("Second")),
            ($"{folder2}/bigThumb.webp", [4, 5, 6]));
        var outer = ZipBytes(("both.zip", inner));

        var read = ReadBytes(outer);
        Assert.Empty(read.Errors);
        Assert.Equal(2, read.Packages.Count);

        var root = Path.Combine(_root, "save");
        var batch = LiveryArchive.ImportMany(read.Packages, Location(root));

        Assert.Empty(batch.Failed);
        Assert.Equal(2, batch.Imported.Count);
        Assert.True(File.Exists(Path.Combine(root, Folder, "C_livery")));
        Assert.True(File.Exists(Path.Combine(root, folder2, "C_livery")));
        Assert.Empty(Directory.GetDirectories(root, "*" + LiveryArchive.ImportSuffix + "*"));
    }

    [Fact]
    public void ImportManyIsolatesFailedPackageAndWritesOthers()
    {
        var zip = Path.Combine(_root, "many.zip");
        Directory.CreateDirectory(_root);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Add(archive, $"{Folder}/C_livery", LiveryCodec.EncodeEnvelope(BuildPayload(123)));
            Add(archive, $"{Folder}/header", BuildHeader());
            Add(archive, $"{Folder}/bigThumb.webp", [1, 2, 3]);
        }
        var pkg = LiveryArchive.Read(zip).Packages.Single();
        var missing = pkg with { ArchivePath = Path.Combine(_root, "missing.zip"), FolderName = "Livery_0999_20260102030405" };

        var root = Path.Combine(_root, "save");
        var batch = LiveryArchive.ImportMany([pkg, missing], Location(root));

        Assert.Single(batch.Imported);
        var failed = Assert.Single(batch.Failed);
        Assert.Equal(missing.FolderName, failed.FolderName);
        Assert.True(File.Exists(Path.Combine(root, Folder, "C_livery")));
        Assert.False(Directory.Exists(Path.Combine(root, missing.FolderName)));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}