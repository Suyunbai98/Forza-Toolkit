using FH6Manager.Core.Backup;

namespace FH6Manager.Cli.Commands;

internal static class BackupCommand
{
    public static int Run(string[] args)
    {
        var action = args.Length > 0 && (args[0] is "verify" or "restore" or "export") ? args[0] : "create";
        var rest = action == "create" ? args : args[1..];

        var profiles = SaveProfiles.DiscoverAll();
        if (profiles.Count == 0)
        {
            Console.Error.WriteLine("未发现存档。");
            return 1;
        }

        var key = CliSupport.GetOption(rest, "--profile");
        var profile = string.IsNullOrWhiteSpace(key)
            ? profiles.Count == 1 ? profiles[0] : null
            : profiles.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        if (profile is null)
        {
            Console.Error.WriteLine("请用 --profile 指定存档：");
            foreach (var p in profiles) Console.Error.WriteLine("  " + p.Key);
            return 1;
        }

        var target = CliSupport.GetOption(rest, "--target");
        if (!string.IsNullOrWhiteSpace(target))
        {
            if (action != "restore")
            {
                Console.Error.WriteLine("--target 参数仅允许在 backup restore 时使用，防止误用空目录覆盖真实备份槽位。");
                return 1;
            }

            profile = profile with
            {
                Location = profile.Location with
                {
                    ContainersRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)),
                },
            };
        }

        var service = new BackupService();
        try
        {
            switch (action)
            {
                case "create":
                {
                    var summary = service.Create(profile, m => Console.WriteLine("  " + m));
                    Console.WriteLine($"备份完成 → {summary.ArchivePath}  ({summary.ArchiveBytes / 1024.0 / 1024:0.0} MB)");
                    Console.WriteLine($"  {summary.Manifest.FileCount} 个文件 · {summary.Manifest.TotalBytes / 1024.0 / 1024:0.0} MB · 指纹 {summary.Manifest.Fingerprint}");
                    Console.WriteLine($"  校验: {service.Verify(profile.Key)}");
                    return 0;
                }

                case "verify":
                    Console.WriteLine(service.Get(profile.Key) is null ? "没有备份" : service.Verify(profile.Key).ToString());
                    return 0;

                case "export":
                {
                    var outPath = CliSupport.GetOption(rest, "--out");
                    if (string.IsNullOrWhiteSpace(outPath))
                        outPath = Path.Combine(Environment.CurrentDirectory, Path.GetFileName(service.ArchivePath(profile.Key)));
                    outPath = service.Export(profile.Key, outPath);
                    Console.WriteLine($"已导出 → {outPath}  ({new FileInfo(outPath).Length / 1024.0 / 1024:0.0} MB)");
                    return 0;
                }

                case "restore":
                    if (!rest.Contains("--yes"))
                    {
                        Console.Error.WriteLine("恢复会覆盖存档内容。确认后加 --yes。");
                        return 1;
                    }

                    var result = service.Restore(profile, m => Console.WriteLine("  " + m));
                    if (result.Outcome == RestoreOutcome.Success)
                    {
                        Console.WriteLine($"恢复完成：写入 {result.Copied}，删除 {result.Deleted}，校验 {result.Verified}");
                        Console.WriteLine($"恢复前快照: {result.PreRestoreArchive}");
                        return 0;
                    }

                    Console.Error.WriteLine(result.Outcome == RestoreOutcome.RolledBack
                        ? $"恢复失败，已自动回滚：{result.Error}"
                        : $"恢复失败，自动回滚未完成：{result.Error}");
                    Console.Error.WriteLine($"恢复前快照: {result.PreRestoreArchive}");
                    if (!string.IsNullOrWhiteSpace(result.RecoveryPath))
                        Console.Error.WriteLine($"未还原的旧文件: {result.RecoveryPath}");
                    return 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("失败: " + ex.Message);
            return 1;
        }

        return 1;
    }
}
