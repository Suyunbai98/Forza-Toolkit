using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class LiveryArchiveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6lv_" + Guid.NewGuid().ToString("N"));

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

    private string CreateContainer(string name, int car)
    {
        var dir = Path.Combine(_root, "saveA", name);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "C_livery"), LiveryCodec.EncodeEnvelope(BuildPayload(car)));
        File.WriteAllBytes(Path.Combine(dir, "header"), BuildHeader("Test Livery", "Tester"));
        File.WriteAllBytes(Path.Combine(dir, "bigThumb.webp"), [1, 2, 3]);
        return dir;
    }

    [Fact]
    public void ExportThenReadRoundTrips()
    {
        var name = "Livery_0123_20260102030405";
        var dir = CreateContainer(name, 123);

        Assert.True(LiveryLibrary.TryRead(dir, CarCatalog.Empty, out var item, out var readError), readError);

        var zip = Path.Combine(_root, "out", "livery.zip");
        LiveryArchive.Export(item, zip);

        using (var archive = ZipFile.OpenRead(zip))
        {
            var names = archive.Entries.Select(e => e.FullName).ToList();
            Assert.Contains(name + "/C_livery", names);
            Assert.Contains(name + "/header", names);
            Assert.All(names, n => Assert.StartsWith(name + "/", n));
        }

        var read = LiveryArchive.Read(zip);
        Assert.Empty(read.Errors);
        var package = Assert.Single(read.Packages);
        Assert.Equal(name, package.FolderName);
        Assert.Equal(123, package.CarId);
        Assert.Equal("Test Livery", package.Title);
        Assert.Equal("Tester", package.Author);
        Assert.NotNull(package.ThumbnailBytes);
    }

    [Fact]
    public void ImportWritesContainerThatCanBeReadBack()
    {
        var name = "Livery_0123_20260102030405";
        var dir = CreateContainer(name, 123);
        Assert.True(LiveryLibrary.TryRead(dir, CarCatalog.Empty, out var item, out _));

        var zip = Path.Combine(_root, "out", "livery.zip");
        LiveryArchive.Export(item, zip);
        var package = LiveryArchive.Read(zip).Packages.Single();

        var targetRoot = Path.Combine(_root, "saveB");
        Directory.CreateDirectory(targetRoot);
        var result = LiveryArchive.Import(package,
            new SaveLocation
            {
                ContainersRoot = targetRoot,
                PgsUserRoot = targetRoot,
                CurrentLink = targetRoot,
                VersionFolder = "1",
            });

        Assert.True(Directory.Exists(Path.Combine(targetRoot, name)));
        Assert.Equal(3, result.FilesWritten);
        Assert.True(LiveryLibrary.TryRead(Path.Combine(targetRoot, name), CarCatalog.Empty, out var imported, out _));
        Assert.Equal(123, imported.CarId);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(targetRoot, name, "bigThumb.webp")));
    }

    [Fact]
    public void RejectsInvalidFolderName()
    {
        var zip = Path.Combine(_root, "bad.zip");
        Directory.CreateDirectory(_root);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("Livery_123_20260102030405/C_livery");
            using var s = entry.Open();
            s.Write(BuildPayload(123));
        }

        var read = LiveryArchive.Read(zip);
        Assert.Empty(read.Packages);
        Assert.Single(read.Errors);
    }

    [Fact]
    public void RejectsMissingPayload()
    {
        var zip = Path.Combine(_root, "bad2.zip");
        Directory.CreateDirectory(_root);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntry("Livery_0123_20260102030405/header");
        }

        var read = LiveryArchive.Read(zip);
        Assert.Empty(read.Packages);
        Assert.Contains("C_livery", read.Errors.Single());
    }

    [Fact]
    public void BrokenZipDoesNotThrow()
    {
        var zip = Path.Combine(_root, "broken.zip");
        Directory.CreateDirectory(_root);
        File.WriteAllText(zip, "not a zip");

        var read = LiveryArchive.Read(zip);
        Assert.Empty(read.Packages);
        Assert.Single(read.Errors);
    }

    [Fact]
    public void ExportOverwritesExistingZipAndLeavesNoTemp()
    {
        var name = "Livery_0123_20260102030405";
        var dir = CreateContainer(name, 123);
        Assert.True(LiveryLibrary.TryRead(dir, CarCatalog.Empty, out var item, out _));
        var outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        var dest = Path.Combine(outDir, "existing.zip");
        File.WriteAllText(dest, "old junk");

        LiveryArchive.Export(item, dest);

        Assert.Empty(Directory.GetFiles(outDir, "*.tmp-*"));
        using (var zip = ZipFile.OpenRead(dest))
            Assert.Contains(name + "/C_livery", zip.Entries.Select(e => e.FullName));
    }

    [Fact]
    public void ExportFailureCleansTempAndKeepsExistingFile()
    {
        var item = new LiveryItem
        {
            ContainerName = "Livery_0123_20260102030405",
            DirectoryPath = Path.Combine(_root, "missing-dir"),
            ContainerCarId = 123,
            CarId = 123,
        };
        var outDir = Path.Combine(_root, "out-fail");
        Directory.CreateDirectory(outDir);
        var dest = Path.Combine(outDir, "existing.zip");
        File.WriteAllText(dest, "old");

        Assert.ThrowsAny<IOException>(() => LiveryArchive.Export(item, dest));

        Assert.Equal("old", File.ReadAllText(dest));
        Assert.Empty(Directory.GetFiles(outDir, "*.tmp-*"));
    }

    [Fact]
    public void ScanDefaultsToHeaderOnlyAndParseSectionsPreservesSectionCount()
    {
        var name = "Livery_0123_20260102030405";
        var dir = CreateContainer(name, 123);
        var saveRoot = Path.GetDirectoryName(dir)!;
        var loc = new SaveLocation
        {
            ContainersRoot = saveRoot,
            PgsUserRoot = saveRoot,
            CurrentLink = saveRoot,
            VersionFolder = "1",
        };

        // 默认 parseSections = false：走轻量 ParseHeader，车号与层数正确且 SectionCount == 0
        var fast = Assert.Single(LiveryLibrary.Scan(loc, CarCatalog.Empty));
        Assert.Equal(123, fast.CarId);
        Assert.Equal(0, fast.SectionCount);
        Assert.Equal("Test Livery", fast.Title);

        // parseSections = true（CLI JSON 兼容）：保留完整 SectionCount
        var full = Assert.Single(LiveryLibrary.Scan(loc, CarCatalog.Empty, parseSections: true));
        Assert.Equal(123, full.CarId);
        Assert.True(full.SectionCount > 0, $"Expected SectionCount > 0 with parseSections: true, got {full.SectionCount}");
    }

    [Fact]
    public void SaveProfilesMeasureSkipsDirectoryReparsePointsWithoutLooping()
    {
        var containersRoot = Path.Combine(_root, "measure-root");
        var container = Path.Combine(containersRoot, "Livery_0100_20260101000000");
        Directory.CreateDirectory(container);
        var sampleFile = Path.Combine(container, "sample.bin");
        File.WriteAllBytes(sampleFile, new byte[128]);

        // 在容器内构造指向父目录的 NTFS Junction（重解析点环），验证 Measure 跳过重解析点不陷入死循环。
        var loopLink = Path.Combine(container, "loop-junction");
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{loopLink}\" \"{containersRoot}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using (var proc = Process.Start(psi)!)
            proc.WaitForExit(5000);

        try
        {
            var (count, bytes, modified) = SaveProfiles.Measure(containersRoot);
            Assert.Equal(1, count);
            Assert.Equal(128, bytes);
            Assert.NotEqual(DateTimeOffset.MinValue, modified);
        }
        finally
        {
            // 删除目录联接本身（不递归删目标）
            try { if (Directory.Exists(loopLink)) Directory.Delete(loopLink, recursive: false); } catch { }
        }
    }

    [Fact]
    public void ReadAndImportRejectArchiveExceedingMaxTotalEntries()
    {
        const int maxEntries = 30;
        Directory.CreateDirectory(_root);
        var zipPath = Path.Combine(_root, "many_empty_entries.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            // 写入 maxEntries + 1 个 0 字节文件条目，绕过字节配额但触发条目数配额。
            for (var i = 0; i < maxEntries + 1; i++)
            {
                var entry = zip.CreateEntry($"Livery_0100_20260101000000/empty_{i:D4}.bin");
                using var _ = entry.Open();
            }
        }

        var tightLimits = new LiveryArchiveLimits(MaxTotalEntries: maxEntries);

        var read = LiveryArchive.Read(zipPath, tightLimits);
        Assert.Empty(read.Packages);
        Assert.Contains(read.Errors, e => e.Contains("累计条目数超过上限", StringComparison.Ordinal));

        var saveRoot = Path.Combine(_root, "import_entry_limit_save");
        Directory.CreateDirectory(saveRoot);
        var location = new SaveLocation
        {
            ContainersRoot = saveRoot,
            PgsUserRoot = saveRoot,
            CurrentLink = saveRoot,
            VersionFolder = "1",
        };
        var fakePkg = new LiveryPackage(
            zipPath,
            "Livery_0100_20260101000000",
            "Livery_0100_20260101000000",
            [],
            "Test",
            "Author",
            null,
            100,
            100,
            null,
            0,
            null,
            null,
            []);

        var ex = Assert.Throws<InvalidDataException>(() =>
            LiveryArchive.Import(fakePkg, location, overwrite: true, limits: tightLimits, allowWhileGameRunning: true));
        Assert.Contains("累计条目数超过上限", ex.Message);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
