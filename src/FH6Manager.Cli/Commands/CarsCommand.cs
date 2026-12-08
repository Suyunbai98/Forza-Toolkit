using System.Text.RegularExpressions;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Save;

namespace FH6Manager.Cli.Commands;

internal static class CarsCommand
{
    public static int Run(string[] args)
    {
        if (args.Contains("--update")) return Update();

        var location = CliSupport.ResolveLocation(args, out _);
        var game = location?.Game ?? GameTitle.FH6;
        var catalog = CarCatalog.LoadDefault(game);
        Console.WriteLine($"车型表: {catalog.Count} 条（{game.DisplayName()}）");

        if (location is null) return 0;

        var ids = new SortedSet<int>();
        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot))
        {
            var m = Regex.Match(Path.GetFileName(dir),
                @"^(?:BaseLivery|Livery|SoulBoundLivery|Tuning)_(\d{4})_");
            if (m.Success) ids.Add(int.Parse(m.Groups[1].Value));
        }

        var missing = ids.Where(id => !catalog.TryGet(id, out _)).ToList();
        Console.WriteLine($"存档内车型: {ids.Count} 个，缺失 {missing.Count} 个" +
                          (missing.Count > 0 ? "：" + string.Join(", ", missing.Take(20)) : string.Empty));
        return 0;
    }

    private static int Update()
    {
        var result = CarTableUpdater.UpdateAsync().GetAwaiter().GetResult();

        if (!result.Ok)
        {
            Console.Error.WriteLine("更新失败: " + result.Error);
            return 1;
        }

        Console.WriteLine($"已更新车型表: {result.Path}（{result.Entries} 条，来源 {result.Source}）");
        return 0;
    }
}
