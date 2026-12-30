using System.Text;
using FH6Manager.Cli.Commands;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var command = args.Length > 0 ? args[0] : "help";
            var rest = args.Skip(1).ToArray();

            return command switch
            {
                "locate" => LocateCommand.Run(rest),
                "scan" => ScanCommand.Run(rest),
                "dump" => DumpCommand.Run(rest),
                "roundtrip" => RoundTripCommand.Run(rest),
                "liveries" => LiveryCommand.Liveries(rest),
                "export" => LiveryCommand.Export(rest),
                "import" => LiveryCommand.Import(rest),
                "thumb" => LiveryCommand.Thumb(rest),
                "cars" => CarsCommand.Run(rest),
                "telemetry" => TelemetryCommand.Run(rest),
                "profiles" => ProfilesCommand.Run(rest),
                "backup" => BackupCommand.Run(rest),
                "check-update" => CheckUpdateCommand.Run(rest),
                "render" => RenderCommand.Run(rest),
                _ => Help(),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("错误: " + ex.Message);
            return 2;
        }
    }

    private static int Help()
    {
        Console.WriteLine("""
FH6 Manager CLI — M0（只读）

  locate                       显示存档定位结果（路径/版本/云同步状态）
  scan [--json] [--no-hash]    扫描全部容器
       [--out <file>]          把 JSON 写到文件
       [--root <dir>]          手动指定 ContainersRoot
  dump <name|prefix>           查看单个容器（header + 载荷结构 + 十六进制）
  roundtrip [--type Livery|Tuning|All]
                               解压→重压缩→比对，验证无损往返
  liveries [--json] [--out <file>] [--root <dir>]
                               列出玩家涂装（排除 BaseLivery / SoulBoundLivery）
  export <dir> [--only <容器名>] [--root <dir>]
                               批量导出涂装压缩包（每个 zip 只含一个涂装目录）
  import <压缩包…> [--dry-run] 读取并导入涂装（支持 zip / 7z / rar / tar）
  thumb <输入> <输出.png>      解码 burG/BCXT 纹理缩略图
  cars [--update]              查看车型表覆盖情况 / 从 forzacardb.top 更新车型表
  telemetry [--game fh5|fh6] [--port 5300] [--seconds 6]
                               监听 Forza UDP 遥测，按指定游戏解析并打印实时数据
  profiles                     列出本机所有存档配置及备份状态
  backup [verify|restore|export] [--profile <key>] [--out <file>] [--target <dir>] [--yes]
                               单槽位备份：创建/校验/恢复（覆盖上一次）
  check-update [--force]       检查在线新版本（GitHub 主源 + Gitee 保底）
  render <subcmd> …            3D 预览 Phase 0 探针（locate-game / inspect-car / export-model / dump-livery / bake）
""");
        return 0;
    }
}
