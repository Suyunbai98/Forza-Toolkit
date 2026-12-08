using FH6Manager.Core.Save;

namespace FH6Manager.Cli.Commands;

internal static class LocateCommand
{
    public static int Run(string[] args)
    {
        var all = SaveLocator.DiscoverAll();
        if (all.Count == 0)
        {
            Console.WriteLine("未发现存档目录。");
            return 1;
        }

        foreach (var loc in all)
        {
            Console.WriteLine($"ContainersRoot : {loc.ContainersRoot}");
            Console.WriteLine($"PGS user root  : {loc.PgsUserRoot}");
            Console.WriteLine($"current ->     : {loc.VersionFolder}");
            Console.WriteLine($"SaveVersion    : {loc.SaveVersion}");
            Console.WriteLine($"AUMID          : {loc.Aumid}");
            Console.WriteLine($"SyncStatus     : {loc.SyncStatus}  UploadVersion: {loc.UploadVersion}");
            Console.WriteLine($"配额/占用      : {CliSupport.FormatBytes(loc.TotalQuotaBytes)} / {CliSupport.FormatBytes(loc.TotalSizeBytes)}");
            Console.WriteLine($"游戏运行中     : {(loc.GameRunning ? "是（写操作会被阻止）" : "否")}");
            Console.WriteLine();
        }

        return 0;
    }
}
