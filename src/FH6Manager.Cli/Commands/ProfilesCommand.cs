using FH6Manager.Core.Backup;

namespace FH6Manager.Cli.Commands;

internal static class ProfilesCommand
{
    public static int Run(string[] args)
    {
        var profiles = SaveProfiles.DiscoverAll();
        if (profiles.Count == 0)
        {
            Console.WriteLine("未发现存档。");
            return 1;
        }

        var service = new BackupService();
        foreach (var profile in profiles)
        {
            var backup = service.Get(profile.Key);
            Console.WriteLine(profile.Key);
            Console.WriteLine($"  账号 {profile.AccountId} · 存档 v{profile.Location.VersionFolder} · 容器 {profile.ContainerCount} · {profile.SizeText}");
            Console.WriteLine($"  SaveVersion {profile.Location.SaveVersion}  最近写入 {profile.LastModified.ToLocalTime():yyyy-MM-dd HH:mm}  游戏运行 {(profile.GameRunning ? "是" : "否")}");
            Console.WriteLine(backup is null
                ? "  备份: 无"
                : $"  备份: {backup.Manifest.CreatedAt:yyyy-MM-dd HH:mm} · {backup.Manifest.FileCount} 文件 · {backup.Manifest.TotalBytes / 1024.0 / 1024:0.0} MB\n        {backup.ArchivePath}");
            Console.WriteLine();
        }

        return 0;
    }
}
