using System.IO.Compression;
using FH6Manager.Core.Cars;
using FH6Manager.Render.Baking;
using FH6Manager.Render.Discovery;
using FH6Manager.Render.IO;
using FH6Manager.Render.Livery;
using FH6Manager.Render.Models;

namespace FH6Manager.Cli.Commands;

internal static class RenderCommand
{
    public static int Run(string[] args)
    {
        if (args.Length == 0)
            return Usage();

        var sub = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        return sub switch
        {
            "locate-game" => LocateGame(rest),
            "inspect-car" => InspectCar(rest),
            "export-model" => ExportModel(rest),
            "dump-livery" => DumpLivery(rest),
            "bake" => Bake(rest),
            _ => Usage(),
        };
    }

    private static int LocateGame(string[] args)
    {
        var gameDir = GetOption(args, "--game-dir");
        var info = GameInstallLocator.Locate(gameDir);
        if (info is null)
        {
            Console.Error.WriteLine("未找到 Forza Horizon 6 安装目录（可使用 --game-dir 手动指定）。");
            return 1;
        }

        Console.WriteLine($"安装目录: {info.InstallRoot}");
        Console.WriteLine($"Media 目录: {info.MediaRoot}");
        Console.WriteLine($"Cars 目录: {info.CarsDirectory}");
        Console.WriteLine($"探测来源: {info.Source}");
        Console.WriteLine($"车包数量: {info.CarZipCount}");
        Console.WriteLine($"可读性: {(info.IsReadable ? "可读" : "受限")}");
        if (!string.IsNullOrWhiteSpace(info.ReadabilityNote))
            Console.WriteLine($"说明: {info.ReadabilityNote}");
        return info.IsReadable ? 0 : 2;
    }

    private static int InspectCar(string[] args)
    {
        if (args.Length < 1) return Usage();
        var target = args[0];
        var gameDir = GetOption(args, "--game-dir");
        var bodyKit = int.TryParse(GetOption(args, "--body-kit"), out var bk) ? Math.Max(0, bk) : 0;

        var (install, zipPath, slug) = ResolveCarZip(target, gameDir);
        if (install is null || zipPath is null) return 1;

        var variants = CarArchiveReader.GetBodyVariants(zipPath);
        var scene = CarArchiveReader.LoadExterior(zipPath, bodyVariantIndex: bodyKit);
        var chunks = scene.Parts
            .SelectMany(p => p.ChunkVersions)
            .GroupBy(kv => kv.Key)
            .ToDictionary(g => g.Key, g => string.Join("/", g.Select(x => x.Value).Distinct()));

        Console.WriteLine($"车型包: {slug} ({Path.GetFileName(zipPath)})");
        Console.WriteLine($"车身套件: {string.Join(", ", variants.Select(v => $"{v.Label} [{v.Index}]"))}");
        Console.WriteLine($"当前套件: [{Math.Clamp(bodyKit, 0, Math.Max(0, variants.Count - 1))}]");
        Console.WriteLine($"加载耗时: {scene.LoadElapsedMs} ms");
        Console.WriteLine($"外观部件: {scene.Parts.Count} 个 .modelbin / {scene.SubMeshCount} 个子网格");
        Console.WriteLine($"总顶点数: {scene.TotalVertices:N0} | 总三角面: {scene.TotalTriangles:N0} | 最大 UV 通道: {scene.MaxUvChannels}");
        Console.WriteLine($"Chunk 版本: {string.Join(", ", chunks.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}"))}");
        Console.WriteLine($"Masks.xml: {(scene.Masks is not null ? $"{scene.Masks.Zones.Count} 个分区（有效 {scene.Masks.Zones.Values.Count(z => z.Valid)}）" : "未找到")}");

        foreach (var role in scene.Parts.SelectMany(p => p.SubMeshes).GroupBy(m => m.MaterialRole).OrderByDescending(g => g.Sum(x => x.TriangleCount)))
            Console.WriteLine($"  材质角色 {role.Key,-12}: {role.Count(),3} 网格, {role.Sum(x => x.TriangleCount),7:N0} 三角面");

        return 0;
    }

    private static int ExportModel(string[] args)
    {
        if (args.Length < 2) return Usage();
        var target = args[0];
        var outPath = args[1];
        var gameDir = GetOption(args, "--game-dir");
        var uv = int.TryParse(GetOption(args, "--uv"), out var uvParsed) ? uvParsed : 0;
        var bodyKit = int.TryParse(GetOption(args, "--body-kit"), out var bk) ? Math.Max(0, bk) : 0;

        var (install, zipPath, slug) = ResolveCarZip(target, gameDir);
        if (install is null || zipPath is null) return 1;

        var scene = CarArchiveReader.LoadExterior(zipPath, bodyVariantIndex: bodyKit);
        if (outPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            MeshExporters.ExportGlb(scene, outPath, primaryUvChannel: uv, liveryUvChannel: 3);
        else
            MeshExporters.ExportObj(scene, outPath, uvChannel: uv);

        var bytes = new FileInfo(outPath).Length;
        Console.WriteLine($"已导出 {slug}: {Path.GetFullPath(outPath)} ({bytes / 1024.0 / 1024.0:0.00} MB, {scene.TotalVertices:N0} 顶点, {scene.TotalTriangles:N0} 三角面, {scene.LoadElapsedMs} ms)");
        return 0;
    }

    private static int DumpLivery(string[] args)
    {
        if (args.Length < 1) return Usage();
        var path = ResolveLiveryFile(args[0]);
        if (path is null) return 1;

        var doc = LiveryDetailParser.ParseFile(path);
        Console.WriteLine($"文件: {path}");
        Console.WriteLine($"vlrc 版本: {doc.Version} | 车号: {doc.CarOrdinal}");
        Console.WriteLine($"艺术区: @0x{doc.ArtworkOffset:X} 长度={doc.ArtworkSize} B | 解析结束偏差={doc.ByteDiff} B");
        Console.WriteLine($"总图层: {doc.TotalLeaves}（含镂空遮罩层 {doc.TotalMaskLeaves}）");
        Console.WriteLine($"yrvl 统计之和: {doc.StatsCounts.Sum(x => (long)x)}");
        Console.WriteLine($"各分区图层（解析/统计）:");
        for (var i = 0; i < LiveryDetailParser.ZoneCount; i++)
        {
            var flat = doc.FlattenZone(i);
            var stat = i < doc.StatsCounts.Count ? doc.StatsCounts[i] : 0;
            if (flat.Count > 0 || stat > 0)
                Console.WriteLine($"  [{i,2}] {LiveryDetailDocument.ZoneNames[i],-12}: {flat.Count,5} / {stat,-5}");
        }
        Console.WriteLine($"车漆材质槽: {doc.PaintSlots.Count} 个 | 车身主漆: {(doc.BodyBaseColor is { } c ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : "未提取")}");
        return doc.ByteDiff == 0 ? 0 : 2;
    }

    private static int Bake(string[] args)
    {
        if (args.Length < 2) return Usage();
        var liveryPath = ResolveLiveryFile(args[0]);
        if (liveryPath is null) return 1;

        var outDir = args[1];
        var gameDir = GetOption(args, "--game-dir");
        var size = int.TryParse(GetOption(args, "--size"), out var parsedSize) ? parsedSize : 2048;

        var doc = LiveryDetailParser.ParseFile(liveryPath);
        LiveryMasksDefinition? masks = null;
        VinylMeshLibrary? vinyls = null;
        string? carZipPath = null;

        try
        {
            var install = GameInstallLocator.Locate(gameDir);
            if (install is not null && install.IsReadable)
            {
                vinyls = VinylMeshLibrary.TryOpenFromMediaRoot(install.MediaRoot);
                if (doc.CarOrdinal is { } carId)
                {
                    var index = new CarAssetIndex(install.CarsDirectory);
                    var catalog = CarCatalog.LoadDefault();
                    if (index.TryResolveCarZip(carId, catalog, out var entry) && entry is not null)
                    {
                        carZipPath = entry.ZipPath;
                        using var zip = SharedFileAccess.OpenZipRead(entry.ZipPath);
                        masks = CarArchiveReader.TryReadMasksXml(zip);
                    }
                }
            }

            var baked = LiveryPreviewBaker.Bake(doc, masks, vinyls, size, carZipPath);
            Directory.CreateDirectory(outDir);
            var bodyPath = Path.Combine(outDir, "body.png");
            var glassPath = Path.Combine(outDir, "glass.png");
            if (baked.BodyPng.Length > 0) File.WriteAllBytes(bodyPath, baked.BodyPng);
            if (baked.GlassPng.Length > 0) File.WriteAllBytes(glassPath, baked.GlassPng);

            Console.WriteLine($"已烘焙 ({baked.Width}x{baked.Height}, {baked.ElapsedMs} ms): {baked.LayersDrawn} 层（回退矩形 {baked.FallbackRects}）");
            Console.WriteLine($"  Body : {bodyPath} ({baked.BodyPng.Length / 1024.0:0.0} KB)");
            Console.WriteLine($"  Glass: {glassPath} ({baked.GlassPng.Length / 1024.0:0.0} KB)");
            return 0;
        }
        finally
        {
            vinyls?.Dispose();
        }
    }

    private static (GameInstallInfo? Install, string? ZipPath, string Slug) ResolveCarZip(string target, string? gameDir)
    {
        var install = GameInstallLocator.Locate(gameDir);
        if (install is null || !install.IsReadable)
        {
            Console.Error.WriteLine(install?.ReadabilityNote ?? "未找到可读的 Forza Horizon 6 安装目录。");
            return (null, null, string.Empty);
        }

        var index = new CarAssetIndex(install.CarsDirectory);
        if (int.TryParse(target, out var ordinal))
        {
            var catalog = CarCatalog.LoadDefault();
            if (index.TryResolveCarZip(ordinal, catalog, out var entry) && entry is not null)
                return (install, entry.ZipPath, entry.Slug);

            Console.Error.WriteLine($"未在车包索引中找到车号 {ordinal}。");
            return (install, null, string.Empty);
        }

        if (index.TryResolveBySlug(target, out var zipPath))
            return (install, zipPath, target);

        Console.Error.WriteLine($"未找到车模包：{target}.zip");
        return (install, null, string.Empty);
    }

    private static string? ResolveLiveryFile(string raw)
    {
        if (File.Exists(raw)) return raw;
        var nested = Path.Combine(raw, "C_livery");
        if (File.Exists(nested)) return nested;
        Console.Error.WriteLine($"未找到 C_livery 文件：{raw}");
        return null;
    }

    private static string? GetOption(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }

        return null;
    }

    private static int Usage()
    {
        Console.WriteLine("""
render 探针命令（Phase 0 资产摸底与 3D 导出验证）：

  render locate-game [--game-dir <dir>]
  render inspect-car <carId|slug> [--body-kit <idx>] [--game-dir <dir>]
  render export-model <carId|slug> <out.obj|out.glb> [--uv 0..4] [--body-kit <idx>] [--game-dir <dir>]
  render dump-livery <liveryDir|C_livery>
  render bake <liveryDir|C_livery> <outDir> [--size 1024|2048|4096] [--game-dir <dir>]
""");
        return 1;
    }
}
