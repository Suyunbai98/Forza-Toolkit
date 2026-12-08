using System.Buffers.Binary;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FH6Manager.Core.Backup;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;
using FH6Manager.Core.Thumbnails;
using SkiaSharp;
using FH6Manager.Core.Scan;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            var command = args.Length > 0 ? args[0] : "help";
            var rest = args.Skip(1).ToArray();

            return command switch
            {
                "locate" => Locate(rest),
                "scan" => Scan(rest),
                "dump" => Dump(rest),
                "roundtrip" => RoundTrip(rest),
                "liveries" => Liveries(rest),
                "export" => Export(rest),
                "import" => Import(rest),
                "thumb" => Thumb(rest),
                "cars" => Cars(rest),
                "telemetry" => TelemetryCommand.Run(rest),
                "profiles" => Profiles(rest),
                "backup" => Backup(rest),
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
  telemetry [--port 5300] [--seconds 6]
                               监听 Forza UDP 遥测，解析并打印实时数据（验证解析器）
  profiles                     列出本机所有存档配置及备份状态
  backup [verify|restore|export] [--profile <key>] [--out <file>] [--target <dir>] [--yes]
                               单槽位备份：创建/校验/恢复（覆盖上一次）
""");
        return 0;
    }

    private static SaveLocation ResolveLocation(string[] args, out string? error)
    {
        error = null;
        var rootIndex = Array.IndexOf(args, "--root");
        if (rootIndex >= 0 && rootIndex + 1 < args.Length)
        {
            var root = args[rootIndex + 1];
            if (!Directory.Exists(root))
            {
                error = $"存档目录不存在: {root}";
                return null!;
            }

            return new SaveLocation
            {
                ContainersRoot = Path.GetFullPath(root),
                PgsUserRoot = Directory.GetParent(root)?.FullName ?? root,
                CurrentLink = Directory.GetParent(root)?.FullName ?? root,
                VersionFolder = "manual",
            };
        }

        var location = SaveLocator.DiscoverDefault();
        if (location is null)
        {
            error = "未找到 FH6 存档。请确认游戏已运行过，或用 --root 指定 ContainersRoot。";
            return null!;
        }

        return location;
    }

    private static int Locate(string[] args)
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
            Console.WriteLine($"配额/占用      : {FormatBytes(loc.TotalQuotaBytes)} / {FormatBytes(loc.TotalSizeBytes)}");
            Console.WriteLine($"游戏运行中     : {(loc.GameRunning ? "是（写操作会被阻止）" : "否")}");
            Console.WriteLine();
        }

        return 0;
    }

    private static int Scan(string[] args)
    {
        var location = ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var hash = !args.Contains("--no-hash");
        var summary = SaveScanner.Scan(location, hash);

        if (args.Contains("--json"))
        {
            var json = JsonSerializer.Serialize(ToPayload(summary), JsonOptions);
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

        Console.WriteLine($"存档目录 : {summary.Location.ContainersRoot}");
        Console.WriteLine($"版本目录 : {summary.Location.VersionFolder}   SaveVersion: {summary.Location.SaveVersion}");
        Console.WriteLine($"容器数量 : {summary.ContainerCount}   总字节: {FormatBytes(summary.TotalBytes)}   耗时: {summary.ElapsedMs} ms");
        Console.WriteLine($"指纹     : {summary.Fingerprint}");
        Console.WriteLine();

        foreach (var group in summary.Containers.GroupBy(c => c.Kind).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  {group.Key,-16} {group.Count(),4}");

        Console.WriteLine();
        Console.WriteLine($"{"类型",-16}{"车号",6}  {"名称",-32}{"作者",-14}{"载荷",10}  {"载荷哈希",16}");
        foreach (var c in summary.Containers.OrderBy(c => c.Kind).ThenBy(c => c.Parsed.CarOrdinal).ThenBy(c => c.Name))
        {
            var name = c.Header?.DisplayName ?? c.Parsed.Slot ?? c.Name;
            var author = c.Header?.Author ?? "-";
            var hashShort = c.PayloadSha256 is null ? "-" : c.PayloadSha256[..12];
            Console.WriteLine($"{c.Kind,-16}{c.Parsed.CarOrdinal?.ToString() ?? "-",6}  {Trunc(name, 32),-32}{Trunc(author, 14),-14}{FormatBytes(c.PayloadBytes),10}  {hashShort,16}");
        }

        var parsed = summary.Containers.Count(c => c.Header?.IsParsed == true);
        var withHeader = summary.Containers.Count(c => c.Header is not null);
        Console.WriteLine();
        Console.WriteLine($"header 解析: {parsed}/{withHeader}");

        return 0;
    }

    private static object ToPayload(ScanSummary summary) => new
    {
        containersRoot = summary.Location.ContainersRoot,
        versionFolder = summary.Location.VersionFolder,
        saveVersion = summary.Location.SaveVersion,
        aumid = summary.Location.Aumid,
        syncStatus = summary.Location.SyncStatus,
        gameRunning = summary.Location.GameRunning,
        fingerprint = summary.Fingerprint,
        elapsedMs = summary.ElapsedMs,
        totalBytes = summary.TotalBytes,
        kindCounts = summary.KindCounts,
        containers = summary.Containers.Select(c => new
        {
            name = c.Name,
            kind = c.Kind.ToString(),
            type = c.Parsed.Type,
            carOrdinal = c.Parsed.CarOrdinal,
            slot = c.Parsed.Slot,
            createdAt = c.Parsed.CreatedAt?.ToString("O"),
            displayName = c.Header?.DisplayName,
            description = c.Header?.Description,
            author = c.Header?.Author,
            headerDate = c.Header?.CreatedAt?.ToString("O"),
            headerParsed = c.Header?.IsParsed ?? false,
            payloadFile = c.PayloadFileName,
            payloadBytes = c.PayloadBytes,
            payloadSha256 = c.PayloadSha256,
            thumbnail = c.ThumbnailFileName,
            totalBytes = c.TotalBytes,
            files = c.Files.Select(f => new { name = f.Name, bytes = f.Bytes }),
        }),
    };

    private static int Dump(string[] args)
    {
        var selector = args.FirstOrDefault(a => !a.StartsWith("--"));
        if (string.IsNullOrWhiteSpace(selector))
        {
            Console.Error.WriteLine("用法: dump <容器名或类型前缀>");
            return 1;
        }

        var location = ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var matches = Directory.EnumerateDirectories(location.ContainersRoot)
            .Select(Path.GetFileName)
            .Where(n => n is not null && (n.Equals(selector, StringComparison.OrdinalIgnoreCase) ||
                                          n.StartsWith(selector, StringComparison.OrdinalIgnoreCase)))
            .Select(n => n!)
            .OrderBy(n => n)
            .ToList();

        if (matches.Count == 0)
        {
            Console.Error.WriteLine($"没有匹配的容器: {selector}");
            return 1;
        }

        if (matches.Count > 1 && !args.Contains("--all"))
        {
            Console.Error.WriteLine($"匹配到 {matches.Count} 个容器，请写全名或加 --all：");
            foreach (var m in matches.Take(30)) Console.Error.WriteLine("  " + m);
            return 1;
        }

        foreach (var name in matches)
        {
            var container = SaveScanner.ReadContainer(Path.Combine(location.ContainersRoot, name));
            Console.WriteLine(new string('=', 78));
            Console.WriteLine(container.Name);
            Console.WriteLine($"  类型 {container.Kind}  车号 {container.Parsed.CarOrdinal?.ToString() ?? "-"}  槽位 {container.Parsed.Slot ?? "-"}  时间 {container.Parsed.CreatedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "-"}");
            Console.WriteLine($"  文件: {string.Join(", ", container.Files.Select(f => $"{f.Name}({f.Bytes})"))}");

            if (container.Header is { } header)
            {
                Console.WriteLine($"  header: format={header.Format} name=\"{header.DisplayName}\" author=\"{header.Author}\" date={header.CreatedAt:yyyy-MM-dd HH:mm:ss} guid={header.Guid}");
                if (header.Description is not null) Console.WriteLine($"          描述: {header.Description}");
                Console.WriteLine($"          解析 {header.ParsedBytes}/{header.Raw.Length} 字节, 剩余 {header.LeftoverBytes}  {(header.ParseError is null ? "" : "错误: " + header.ParseError)}");
            }

            if (container.PayloadFileName is { } payloadName)
            {
                var path = Path.Combine(container.DirectoryPath, payloadName);
                var bytes = File.ReadAllBytes(path);
                Console.WriteLine($"  载荷 {payloadName}  {bytes.Length} 字节  sha256={container.PayloadSha256}");

                if (container.Kind is ContainerKind.Livery or ContainerKind.BaseLivery or ContainerKind.SoulBoundLivery)
                    DumpLivery(bytes);
                else if (container.Kind == ContainerKind.Tuning)
                    DumpTuning(bytes);
                else
                    Console.WriteLine("  " + HexPreview(bytes, 32));
            }
        }

        return 0;
    }

    private static void DumpLivery(byte[] file)
    {
        if (!LiveryCodec.TryDecodeEnvelope(file, out var envelope, out var error))
        {
            Console.WriteLine($"  zlib 解包失败: {error}");
            Console.WriteLine("  " + HexPreview(file, 32));
            return;
        }

        Console.WriteLine($"  信封: 压缩 {envelope!.CompressedLength} -> 解压 {envelope.UncompressedLength}");
        var doc = LiveryCodec.Parse(envelope.Payload);
        Console.WriteLine($"  vlrc v{doc.Header.Version}  carOrdinal={doc.Header.CarOrdinal}  flags={doc.Header.Flags1}/{doc.Header.Flags2}  count={doc.Header.Count}");
        foreach (var tag in doc.Tags.Take(8))
            Console.WriteLine($"    [{tag.Tag}] offset={tag.Offset} value={tag.Value} gap={tag.GapToNext}");
        foreach (var warning in doc.Warnings) Console.WriteLine("    ! " + warning);
        Console.WriteLine("  " + HexPreview(envelope.Payload, 48));
    }

    private static void DumpTuning(byte[] data)
    {
        var doc = TuningCodec.Parse(data);
        Console.WriteLine($"  tuning v{doc.Version}.{doc.Variant} carOrdinal={doc.CarOrdinal} a={doc.A} b={doc.B} body={doc.BodyBytes}B");
        Console.WriteLine($"  -1(int32) 数量: {doc.NegativeOnes}   合理 float32 数量: {doc.PlausibleFloats}");
        foreach (var warning in doc.Warnings) Console.WriteLine("    ! " + warning);

        var ints = new List<string>();
        for (var o = TuningCodec.HeaderBytes; o + 4 <= Math.Min(data.Length, TuningCodec.HeaderBytes + 64); o += 4)
            ints.Add(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(o)).ToString());
        Console.WriteLine("  前 16 个 int32: " + string.Join(", ", ints));
        Console.WriteLine("  " + HexPreview(data, 40));
    }



    private static int Profiles(string[] args)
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

    private static int Backup(string[] args)
    {
        var action = args.Length > 0 && (args[0] is "verify" or "restore" or "export") ? args[0] : "create";
        var rest = action == "create" ? args : args[1..];

        var profiles = SaveProfiles.DiscoverAll();
        if (profiles.Count == 0)
        {
            Console.Error.WriteLine("未发现存档。");
            return 1;
        }

        var key = GetOption(rest, "--profile");
        var profile = string.IsNullOrWhiteSpace(key)
            ? profiles.Count == 1 ? profiles[0] : null
            : profiles.FirstOrDefault(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        if (profile is null)
        {
            Console.Error.WriteLine("请用 --profile 指定存档：");
            foreach (var p in profiles) Console.Error.WriteLine("  " + p.Key);
            return 1;
        }

        var target = GetOption(rest, "--target");
        if (!string.IsNullOrWhiteSpace(target))
            profile = profile with
            {
                Location = profile.Location with { ContainersRoot = Path.GetFullPath(target) },
            };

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
                    var outPath = GetOption(rest, "--out");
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

    private static int Liveries(string[] args)
    {
        var location = ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var catalog = CarCatalog.LoadDefault(location.Game);
        if (catalog.Count == 0)
            Console.Error.WriteLine("[warn] 未找到 car_ids.json，车名将显示为 Car #<id>");

        var items = LiveryLibrary.Scan(location, catalog);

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
            }), JsonOptions);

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
            Console.WriteLine($"{flag}{i.CarId,4}  {Trunc(i.CarLabel, 40),-40}{Trunc(i.DisplayTitle, 34),-34}{Trunc(i.Author ?? "-", 16),-16}{i.SortTime.ToLocalTime():yyyy-MM-dd HH:mm}  {FormatBytes(i.PayloadBytes),8}  {(i.ThumbnailPath is null ? "-" : "✓")}");
        }

        return 0;
    }


    private static int Export(string[] args)
    {
        var location = ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var outDir = Path.GetFullPath(GetOption(args, "--out") ?? DefaultOutDir(args) ?? "_export");
        var only = GetOption(args, "--only");
        var items = LiveryLibrary.Scan(location, CarCatalog.LoadDefault());
        if (!string.IsNullOrWhiteSpace(only))
            items = items.Where(i => i.ContainerName.Contains(only, StringComparison.OrdinalIgnoreCase)).ToList();

        if (items.Count == 0)
        {
            Console.Error.WriteLine("没有匹配的涂装");
            return 1;
        }

        foreach (var path in LiveryArchive.ExportMany(items, outDir))
            Console.WriteLine($"导出 {path}  ({FormatBytes(new FileInfo(path).Length)})");

        Console.WriteLine($"共 {items.Count} 个 → {outDir}");
        return 0;
    }

    private static int Import(string[] args)
    {
        var location = ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var zips = CollectPositionals(args, ["--root"]);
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

            var read = LiveryArchive.Read(zip, catalog);
            packages.AddRange(read.Packages);
            failures.AddRange(read.Errors);

            foreach (var pkg in read.Packages)
                Console.WriteLine($"读取成功: {pkg.FolderName}  车 {pkg.CarId}  «{pkg.DisplayTitle}»  {pkg.Author}");
        }

        foreach (var failure in failures)
            Console.Error.WriteLine("读取失败: " + failure);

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

        var ok = 0;
        foreach (var pkg in packages)
        {
            try
            {
                var result = LiveryArchive.Import(pkg, location);
                ok++;
                Console.WriteLine($"导入成功: {result.FolderName}  ({FormatBytes(result.Bytes)})");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"导入失败: {pkg.FolderName}: {ex.Message}");
            }
        }

        Console.WriteLine($"完成：成功 {ok} / {packages.Count}，读取失败 {failures.Count}");
        return ok == packages.Count && failures.Count == 0 ? 0 : 0;
    }


    private static string? GetOption(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string? DefaultOutDir(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--")) { i++; continue; }
            return args[i];
        }

        return null;
    }

    private static List<string> CollectPositionals(string[] args, string[] valueOptions)
    {
        var list = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--"))
            {
                if (valueOptions.Contains(a)) i++;
                continue;
            }

            list.Add(a);
        }

        return list;
    }

    private static int Thumb(string[] args)
    {
        var files = CollectPositionals(args, []);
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
    private static int Cars(string[] args)
    {
        if (args.Contains("--update")) return UpdateCars();

        var location = ResolveLocation(args, out _);
        var game = location?.Game ?? GameTitle.FH6;
        var catalog = CarCatalog.LoadDefault(game);
        Console.WriteLine($"车型表: {catalog.Count} 条（{game.DisplayName()}）");

        if (location is null) return 0;

        var ids = new SortedSet<int>();
        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot))
        {
            var m = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(dir),
                @"^(?:BaseLivery|Livery|SoulBoundLivery|Tuning)_(\d{4})_");
            if (m.Success) ids.Add(int.Parse(m.Groups[1].Value));
        }

        var missing = ids.Where(id => !catalog.TryGet(id, out _)).ToList();
        Console.WriteLine($"存档内车型: {ids.Count} 个，缺失 {missing.Count} 个" +
                          (missing.Count > 0 ? "：" + string.Join(", ", missing.Take(20)) : string.Empty));
        return 0;
    }

    private static int UpdateCars()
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

    private static int RoundTrip(string[] args)
    {
        var typeIndex = Array.IndexOf(args, "--type");
        var type = typeIndex >= 0 && typeIndex + 1 < args.Length ? args[typeIndex + 1] : "All";

        var location = ResolveLocation(args, out var error);
        if (location is null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        var pass = 0;
        var fail = 0;
        var skipped = 0;

        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot).OrderBy(d => d))
        {
            var name = Path.GetFileName(dir);
            var kind = ContainerName.Parse(name).Kind;

            if (type is not "All" && !kind.ToString().Equals(type, StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }

            if (kind is not (ContainerKind.Livery or ContainerKind.BaseLivery or ContainerKind.SoulBoundLivery or ContainerKind.Tuning))
            {
                skipped++;
                continue;
            }

            var container = SaveScanner.ReadContainer(dir, hash: false);
            if (container.PayloadFileName is null)
            {
                skipped++;
                continue;
            }

            var bytes = File.ReadAllBytes(Path.Combine(dir, container.PayloadFileName));

            try
            {
                if (kind == ContainerKind.Tuning)
                {
                    var doc = TuningCodec.Parse(bytes);
                    var ok = doc.Version == TuningCodec.ExpectedVersion && bytes.Length > TuningCodec.HeaderBytes;
                    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}  ({bytes.Length}B, car {doc.CarOrdinal})");
                    if (ok) pass++; else fail++;
                    continue;
                }

                if (!LiveryCodec.TryDecodeEnvelope(bytes, out var envelope, out var decodeError))
                    throw new InvalidDataException(decodeError);

                var reencoded = LiveryCodec.EncodeEnvelope(envelope!.Payload);
                if (!LiveryCodec.TryDecodeEnvelope(reencoded, out var second, out var secondError))
                    throw new InvalidDataException("re-decode: " + secondError);

                var identical = envelope.Payload.AsSpan().SequenceEqual(second!.Payload);
                var consistent = envelope.Payload.Length == envelope.UncompressedLength;
                var doc2 = LiveryCodec.Parse(envelope.Payload);

                var good = identical && consistent;
                Console.WriteLine($"{(good ? "PASS" : "FAIL")}  {name}  {bytes.Length}B -> {envelope.Payload.Length}B  tags={doc2.Tags.Count}  re-encode {reencoded.Length}B");
                if (good) pass++; else fail++;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAIL  {name}  {ex.Message}");
                fail++;
            }
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {pass}  失败 {fail}  跳过 {skipped}");
        return fail == 0 ? 0 : 1;
    }

    private static string HexPreview(byte[] data, int n)
    {
        var take = Math.Min(n, data.Length);
        var sb = new StringBuilder(take * 3);
        for (var i = 0; i < take; i++)
        {
            sb.Append(data[i].ToString("x2"));
            if (i % 16 == 15) sb.Append(' ');
        }
        return sb.ToString().Trim() + (data.Length > take ? $" … (+{data.Length - take}B)" : "");
    }

    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static string FormatBytes(long? bytes)
    {
        if (bytes is null) return "-";
        double v = bytes.Value;
        string[] units = ["B", "KB", "MB", "GB"];
        var unit = 0;
        while (v >= 1024 && unit < units.Length - 1) { v /= 1024; unit++; }
        return $"{v:0.#}{units[unit]}";
    }
}
