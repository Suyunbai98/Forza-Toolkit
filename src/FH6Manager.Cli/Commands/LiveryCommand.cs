using System.Text;
using System.Text.Json;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;

namespace FH6Manager.Cli.Commands;

internal static class LiveryCommand
{
    public static int Liveries(string[] args)
    {
        var location = CliSupport.ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var catalog = CarCatalog.LoadDefault(location.Game);
        if (catalog.Count == 0)
            Console.Error.WriteLine("[warn] 未找到 car_ids.json，车名将显示为 Car #<id>");

        var items = LiveryLibrary.Scan(location, catalog, parseSections: true);

        if (args.Contains("--json"))
        {
            var json = JsonSerializer.Serialize(items.Select(i => new
            {
                container = i.ContainerName,
                carId = i.CarId,
                containerCarId = i.ContainerCarId,
                carIdMismatch = i.CarIdMismatch,
                carName = i.CarName,
                carModel = i.CarModel,
                title = i.DisplayTitle,
                author = i.Author,
                description = i.Description,
                createdAt = i.CreatedAt?.ToString("O"),
                payloadVersion = i.PayloadVersion,
                sections = i.SectionCount,
                payloadBytes = i.PayloadBytes,
                thumbnail = i.ThumbnailFileName,
                directory = i.DirectoryPath,
            }), CliSupport.JsonOptions);

            var outIndex = Array.IndexOf(args, "--out");
            if (outIndex >= 0 && outIndex + 1 < args.Length)
            {
                var outPath = Path.GetFullPath(args[outIndex + 1]);
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                File.WriteAllText(outPath, json, new UTF8Encoding(false));
                Console.WriteLine($"JSON 已写入 {outPath}");
            }
            else
            {
                Console.WriteLine(json);
            }

            return 0;
        }

        Console.WriteLine($"涂装数量 : {items.Count}   车表: {catalog.Count} 条");
        var mismatched = items.Count(i => i.CarIdMismatch);
        if (mismatched > 0) Console.WriteLine($"车号不一致 : {mismatched} 个（已以文件内编号为准）");
        Console.WriteLine();

        Console.WriteLine($"{"车号",5}  {"车型",-40}{"标题",-34}{"作者",-16}{"时间",-17}{"大小",8}  图");
        foreach (var i in items)
        {
            var flag = i.CarIdMismatch ? "!" : " ";
            Console.WriteLine($"{flag}{i.CarId,4}  {CliSupport.Trunc(i.CarLabel, 40),-40}{CliSupport.Trunc(i.DisplayTitle, 34),-34}{CliSupport.Trunc(i.Author ?? "-", 16),-16}{i.SortTime.ToLocalTime():yyyy-MM-dd HH:mm}  {CliSupport.FormatBytes(i.PayloadBytes),8}  {(i.ThumbnailPath is null ? "-" : "✓")}");
        }

        return 0;
    }

    public static int Export(string[] args)
    {
        var location = CliSupport.ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var outDir = Path.GetFullPath(CliSupport.GetOption(args, "--out") ?? CliSupport.DefaultOutDir(args) ?? "_export");
        var only = CliSupport.GetOption(args, "--only");
        var items = LiveryLibrary.Scan(location, CarCatalog.LoadDefault());
        if (!string.IsNullOrWhiteSpace(only))
            items = items.Where(i => i.ContainerName.Contains(only, StringComparison.OrdinalIgnoreCase)).ToList();

        if (items.Count == 0)
        {
            Console.Error.WriteLine("没有匹配的涂装");
            return 1;
        }

        foreach (var path in LiveryArchive.ExportMany(items, outDir))
            Console.WriteLine($"导出 {path}  ({CliSupport.FormatBytes(new FileInfo(path).Length)})");

        Console.WriteLine($"共 {items.Count} 个 → {outDir}");
        return 0;
    }

    public static int Import(string[] args)
    {
        var location = CliSupport.ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var zips = CliSupport.CollectPositionals(args, ["--root"]);
        if (zips.Count == 0)
        {
            Console.Error.WriteLine("用法: import <涂装.zip…> [--dry-run] [--root <存档目录>]");
            return 1;
        }

        var catalog = CarCatalog.LoadDefault(location.Game);
        var packages = new List<LiveryPackage>();
        var failures = new List<string>();

        foreach (var zip in zips)
        {
            if (!File.Exists(zip))
            {
                failures.Add($"{Path.GetFileName(zip)}: 文件不存在");
                continue;
            }

            var read = LiveryArchive.Read(zip);
            packages.AddRange(read.Packages);
            failures.AddRange(read.Errors);

            foreach (var pkg in read.Packages)
                Console.WriteLine($"读取成功: {pkg.FolderName}  车 {pkg.CarId}  «{pkg.DisplayTitle}»  {pkg.Author}");
        }

        foreach (var failure in failures)
            Console.Error.WriteLine("读取失败: " + failure);

        // 同批次同名 FolderName 去重：保留最先出现的来源，后续来源跳过并警告，避免虚报成功数。
        var uniquePackages = new List<LiveryPackage>(packages.Count);
        var seenFolders = new Dictionary<string, LiveryPackage>(StringComparer.OrdinalIgnoreCase);
        foreach (var pkg in packages)
        {
            if (seenFolders.TryGetValue(pkg.FolderName, out var kept))
            {
                Console.Error.WriteLine(
                    $"警告: 同批次重复涂装目录 {pkg.FolderName}，保留 {SourceLabel(kept)}，跳过 {SourceLabel(pkg)}");
                continue;
            }
            seenFolders[pkg.FolderName] = pkg;
            uniquePackages.Add(pkg);
        }
        packages = uniquePackages;

        if (packages.Count == 0)
        {
            Console.Error.WriteLine("未读取到涂装");
            return 1;
        }

        if (args.Contains("--dry-run"))
        {
            Console.WriteLine($"预览完成：可导入 {packages.Count} 个，失败 {failures.Count} 个（未写入）");
            return 0;
        }

        if (location.GameRunning || SaveLocator.IsGameRunning())
        {
            Console.Error.WriteLine("游戏正在运行，请先退出游戏再导入。");
            return 1;
        }

        var batch = LiveryArchive.ImportMany(packages, location);
        foreach (var result in batch.Imported)
            Console.WriteLine($"导入成功: {result.FolderName}  ({CliSupport.FormatBytes(result.Bytes)})");
        foreach (var failure in batch.Failed)
            Console.Error.WriteLine($"导入失败: {failure.FolderName}: {failure.Message}");

        Console.WriteLine($"完成：成功 {batch.Imported.Count} / {packages.Count}，读取失败 {failures.Count}");
        return batch.Imported.Count == packages.Count && failures.Count == 0 ? 0 : 1;
    }

    private static string SourceLabel(LiveryPackage package) =>
        string.Equals(package.EntryPrefix, package.FolderName, StringComparison.OrdinalIgnoreCase)
            ? package.DisplaySource
            : $"{package.DisplaySource}（{package.EntryPrefix}）";

    public static int Thumb(string[] args)
    {
        var files = CliSupport.CollectPositionals(args, []);
        if (files.Count < 2)
        {
            Console.Error.WriteLine("用法: thumb <输入文件> <输出.png>");
            return 1;
        }

        var bytes = File.ReadAllBytes(files[0]);
        if (!BurGTexture.IsBurG(bytes))
        {
            Console.WriteLine("不是 burG 纹理");
            return 1;
        }

        if (!BurGTexture.TryDecode(bytes, out var texture, out var error) || texture is null)
        {
            Console.Error.WriteLine("解码失败: " + error);
            return 1;
        }

        using var bitmap = new SKBitmap(new SKImageInfo(texture.Width, texture.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        System.Runtime.InteropServices.Marshal.Copy(texture.Bgra, 0, bitmap.GetPixels(), texture.Bgra.Length);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var output = Path.GetFullPath(files[1]);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        using (var stream = File.Create(output)) data.SaveTo(stream);

        Console.WriteLine($"解码成功 {texture.Width}x{texture.Height} → {output}");
        return 0;
    }
}
