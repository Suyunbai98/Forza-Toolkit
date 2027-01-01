using System.IO;
using System.IO.Compression;
using FH6Launcher;
using FH6Manager.App.ViewModels;
using FH6Manager.Core.Updates;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class UpdateApplierTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6_applier_" + Guid.NewGuid().ToString("N"));

    public UpdateApplierTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* 忽略 */ }
    }

    private static void WriteFile(string path, string content, DateTime? lastWriteUtc = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        if (lastWriteUtc is { } utc)
            File.SetLastWriteTimeUtc(path, utc);
    }

    [Fact]
    public void ApplyReplacesFilesPrunesOrphansAndPreservesUserData()
    {
        var target = Path.Combine(_root, "target");
        var source = Path.Combine(_root, "source");
        var backup = Path.Combine(_root, "backup");

        // 旧版安装内容 + 用户运行态数据
        WriteFile(Path.Combine(target, "启动 FH6 工具箱.exe"), "old-launcher");
        WriteFile(Path.Combine(target, "程序", "FH6Manager.exe"), "old-app");
        WriteFile(Path.Combine(target, "程序", "old-obsolete.dll"), "obsolete");
        WriteFile(Path.Combine(target, "程序", "settings.json"), "{\"theme\":\"Light\"}");
        WriteFile(Path.Combine(target, "程序", "settings.json.bak"), "{\"theme\":\"Dark\"}");
        WriteFile(Path.Combine(target, "程序", "cache", "thumbs", "abc.png"), "thumb-data");
        WriteFile(Path.Combine(target, "备份", "u_123.zip"), "save-backup");
        WriteFile(Path.Combine(target, "logs", "startup.log"), "old-log");
        WriteFile(Path.Combine(target, "文档", "FH6工具箱-使用说明-V1.0.9.md"), "old-doc");
        // 用户更新过的较新且大于 10KB 的在线车型表
        WriteFile(Path.Combine(target, "数据", "cars-gitee.json"), new string('u', 12 * 1024), DateTime.UtcNow.AddDays(1));

        // 新版更新包内容
        WriteFile(Path.Combine(source, "启动 FH6 工具箱.exe"), "new-launcher");
        WriteFile(Path.Combine(source, "程序", "FH6Manager.exe"), "new-app");
        WriteFile(Path.Combine(source, "程序", "new-feature.dll"), "new-dll");
        WriteFile(Path.Combine(source, "程序", "settings.json"), "should-not-overwrite");
        WriteFile(Path.Combine(source, "文档", "FH6工具箱-使用说明-V1.1.0.md"), "new-doc");
        WriteFile(Path.Combine(source, "数据", "cars-gitee.json"), "older-bundled-cars", DateTime.UtcNow.AddDays(-5));

        var exit = UpdateApplier.Run([
            "--pid", "0",
            "--source", source,
            "--target", target,
            "--backup", backup,
            "--launch", "",
            "--version", "1.1.0",
            "--no-ui",
        ]);

        Assert.Equal(0, exit);

        // 新文件到位
        Assert.Equal("new-launcher", File.ReadAllText(Path.Combine(target, "启动 FH6 工具箱.exe")));
        Assert.Equal("new-app", File.ReadAllText(Path.Combine(target, "程序", "FH6Manager.exe")));
        Assert.Equal("new-dll", File.ReadAllText(Path.Combine(target, "程序", "new-feature.dll")));
        Assert.Equal("new-doc", File.ReadAllText(Path.Combine(target, "文档", "FH6工具箱-使用说明-V1.1.0.md")));

        // 孤儿旧文件被移走
        Assert.False(File.Exists(Path.Combine(target, "程序", "old-obsolete.dll")));
        Assert.False(File.Exists(Path.Combine(target, "文档", "FH6工具箱-使用说明-V1.0.9.md")));

        // 用户数据白名单完整保留
        Assert.Equal("{\"theme\":\"Light\"}", File.ReadAllText(Path.Combine(target, "程序", "settings.json")));
        Assert.Equal("{\"theme\":\"Dark\"}", File.ReadAllText(Path.Combine(target, "程序", "settings.json.bak")));
        Assert.Equal("thumb-data", File.ReadAllText(Path.Combine(target, "程序", "cache", "thumbs", "abc.png")));
        Assert.Equal("save-backup", File.ReadAllText(Path.Combine(target, "备份", "u_123.zip")));
        Assert.Equal("old-log", File.ReadAllText(Path.Combine(target, "logs", "startup.log")));
        Assert.Equal(12 * 1024, new FileInfo(Path.Combine(target, "数据", "cars-gitee.json")).Length);
    }

    [Fact]
    public void LockedTargetFileTriggersFullRollback()
    {
        var target = Path.Combine(_root, "target_lock");
        var source = Path.Combine(_root, "source_lock");
        var backup = Path.Combine(_root, "backup_lock");

        WriteFile(Path.Combine(target, "程序", "a.dll"), "old-a");
        WriteFile(Path.Combine(target, "程序", "locked.dll"), "old-locked");
        WriteFile(Path.Combine(target, "程序", "settings.json"), "keep-me");

        WriteFile(Path.Combine(source, "程序", "FH6Manager.exe"), "new-app");
        WriteFile(Path.Combine(source, "程序", "a.dll"), "new-a");
        WriteFile(Path.Combine(source, "程序", "locked.dll"), "new-locked");
        WriteFile(Path.Combine(source, "程序", "brand-new.dll"), "brand-new");

        // 锁定目标文件，制造移动/写入失败
        int exit;
        using (new FileStream(Path.Combine(target, "程序", "locked.dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            exit = UpdateApplier.Run([
                "--pid", "0",
                "--source", source,
                "--target", target,
                "--backup", backup,
                "--launch", "",
                "--version", "1.1.0",
                "--no-ui",
            ]);
        }

        Assert.NotEqual(0, exit);
        // 全部回滚到旧版本，新文件未残留
        Assert.Equal("old-a", File.ReadAllText(Path.Combine(target, "程序", "a.dll")));
        Assert.Equal("old-locked", File.ReadAllText(Path.Combine(target, "程序", "locked.dll")));
        Assert.Equal("keep-me", File.ReadAllText(Path.Combine(target, "程序", "settings.json")));
        Assert.False(File.Exists(Path.Combine(target, "程序", "brand-new.dll")));
    }

    [Fact]
    public void UpdatedToArgAndNavItemBadgeWork()
    {
        App.ParseArgs(["--updated-to", "1.2.3"]);
        Assert.Equal("1.2.3", App.UpdatedToVersion);

        var nav = new NavItem("settings", "设置", "SETTINGS", "\uE713");
        var raised = new List<string?>();
        nav.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        nav.HasBadge = true;
        nav.BadgeToolTip = "发现新版本 V1.2.3";

        Assert.True(nav.HasBadge);
        Assert.Contains(nameof(NavItem.HasBadge), raised);
        Assert.Contains(nameof(NavItem.BadgeToolTip), raised);
    }

    [Fact]
    public void EndToEndExtractZipAndApplyPreservesNewerCarAndWheelTables()
    {
        var target = Path.Combine(_root, "e2e_target");
        var backup = Path.Combine(_root, "e2e_backup");
        var zipPath = Path.Combine(_root, "e2e_pkg.zip");
        var staged = Path.Combine(_root, "e2e_staged");

        var oldUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newerUtc = DateTime.UtcNow.AddDays(1);

        WriteFile(Path.Combine(target, "程序", "FH6Manager.exe"), "old-app");
        WriteFile(Path.Combine(target, "数据", "cars-gitee.json"), new string('c', 12 * 1024), newerUtc);
        WriteFile(Path.Combine(target, "数据", "car_wheel_specs.json"), "{\"wheels\":true}", newerUtc);

        using (var fs = File.Create(zipPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            static void Add(ZipArchive z, string name, string body, DateTime utc)
            {
                var e = z.CreateEntry(name);
                e.LastWriteTime = new DateTimeOffset(utc);
                using var w = new StreamWriter(e.Open());
                w.Write(body);
            }
            Add(zip, "Forza-Toolkit/程序/FH6Manager.exe", "new-app", oldUtc);
            Add(zip, "Forza-Toolkit/数据/cars-gitee.json", "older-cars", oldUtc);
            Add(zip, "Forza-Toolkit/数据/car_wheel_specs.json", "older-wheels", oldUtc);
        }

        UpdateDownloadService.ExtractZipSafely(zipPath, staged);
        var sourceRoot = Path.Combine(staged, "Forza-Toolkit");

        var exit = UpdateApplier.Run([
            "--pid", "0",
            "--source", sourceRoot,
            "--target", target,
            "--backup", backup,
            "--launch", "",
            "--version", "1.1.1",
            "--no-ui",
        ]);

        Assert.Equal(0, exit);
        Assert.Equal("new-app", File.ReadAllText(Path.Combine(target, "程序", "FH6Manager.exe")));
        Assert.Equal(12 * 1024, new FileInfo(Path.Combine(target, "数据", "cars-gitee.json")).Length);
        Assert.Equal("{\"wheels\":true}", File.ReadAllText(Path.Combine(target, "数据", "car_wheel_specs.json")));
    }

    [Fact]
    public void AbortsWhenApplyingOrRollbackFailedMarkerExistsWithoutDeletingBackup()
    {
        var target = Path.Combine(_root, "marker_target");
        var source = Path.Combine(_root, "marker_source");
        var backup = Path.Combine(target, ".update", "backup");

        WriteFile(Path.Combine(target, "程序", "FH6Manager.exe"), "old-app");
        WriteFile(Path.Combine(source, "程序", "FH6Manager.exe"), "new-app");
        WriteFile(Path.Combine(backup, "程序", "FH6Manager.exe"), "rescue-backup");
        WriteFile(Path.Combine(target, ".update", "APPLYING"), "version=1.1.0");

        var exit = UpdateApplier.Run([
            "--pid", "0",
            "--source", source,
            "--target", target,
            "--backup", backup,
            "--launch", "",
            "--version", "1.1.1",
            "--no-ui",
        ]);

        Assert.Equal(23, exit);
        Assert.Equal("rescue-backup", File.ReadAllText(Path.Combine(backup, "程序", "FH6Manager.exe")));
        Assert.Equal("old-app", File.ReadAllText(Path.Combine(target, "程序", "FH6Manager.exe")));
    }

    [Fact]
    public void AbortsWhenSourceMissingAppExecutableWithoutTouchingTarget()
    {
        var target = Path.Combine(_root, "empty_src_target");
        var source = Path.Combine(_root, "empty_src");
        var backup = Path.Combine(_root, "empty_src_backup");
        Directory.CreateDirectory(source);
        WriteFile(Path.Combine(target, "程序", "FH6Manager.exe"), "keep-app");

        var exit = UpdateApplier.Run([
            "--pid", "0",
            "--source", source,
            "--target", target,
            "--backup", backup,
            "--launch", "",
            "--version", "1.1.1",
            "--no-ui",
        ]);

        Assert.Equal(15, exit);
        Assert.Equal("keep-app", File.ReadAllText(Path.Combine(target, "程序", "FH6Manager.exe")));
    }
}
