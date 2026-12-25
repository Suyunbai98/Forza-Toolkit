using System.Text.Json;
using System.Text.RegularExpressions;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Cars;

public sealed record CarInfo(int Id, string Model, string Name, string? Version);

/// <summary>
/// 车号 → 车型名 对照表。支持两种数据源并合并：
///   1) car_ids.json           { "247": { "model": "...", "name": "...", "version": "..." } }
///   2) cars-gitee.json        { "_updated": "...", "fh6": { "247": "1969 Toyota 2000GT" } }
/// 同名车号以带 model 的条目优先，另一份只用于补齐缺失车号。
/// </summary>
public sealed class CarCatalog
{
    private readonly IReadOnlyDictionary<int, CarInfo> _cars;

    private CarCatalog(IReadOnlyDictionary<int, CarInfo> cars) => _cars = cars;

    public static CarCatalog Empty { get; } = new(new Dictionary<int, CarInfo>());

    public int Count => _cars.Count;

    public bool TryGet(int id, out CarInfo car) => _cars.TryGetValue(id, out car!);

    public string DisplayName(int id) => _cars.TryGetValue(id, out var car) ? car.Name : $"Car #{id}";

    public static CarCatalog Load(string path, GameTitle game = GameTitle.FH6) => LoadMerged([path], game);

    public static CarCatalog LoadMerged(IEnumerable<string> paths, GameTitle game = GameTitle.FH6)
    {
        var merged = new Dictionary<int, CarInfo>();
        var onlineNamed = new HashSet<int>();

        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;

            try
            {
                foreach (var car in ParseFile(path, game))
                {
                    if (!merged.TryGetValue(car.Id, out var existing))
                    {
                        merged[car.Id] = car with { Name = NormalizeName(car.Name) };
                        if (string.IsNullOrWhiteSpace(car.Model)) onlineNamed.Add(car.Id);
                        continue;
                    }

                    // 命名优先取在线表（无 model 字段）；多个在线表时先加载的优先（用户更新目录在程序/仓库目录之前），
                    // model/version 取本地表。
                    var preferNewName = string.IsNullOrWhiteSpace(car.Model) && !onlineNamed.Contains(car.Id);
                    var name = preferNewName ? car.Name : existing.Name;
                    if (preferNewName) onlineNamed.Add(car.Id);

                    var model = !string.IsNullOrWhiteSpace(existing.Model) ? existing.Model : car.Model;

                    // 在线表先到时 Version 只有 "FH6"；本地表（带 model）的 "FH5, FH6" 更完整，优先采用。
                    var takeLocalVersion = string.IsNullOrWhiteSpace(existing.Model) &&
                                           !string.IsNullOrWhiteSpace(car.Model) &&
                                           !string.IsNullOrWhiteSpace(car.Version);
                    var version = takeLocalVersion
                        ? car.Version
                        : (!string.IsNullOrWhiteSpace(existing.Version) ? existing.Version : car.Version);

                    merged[car.Id] = existing with
                    {
                        Name = NormalizeName(name),
                        Model = model,
                        Version = version,
                    };
                }
            }
            catch (Exception)
            {
                // 单个数据源损坏不影响其它来源
            }
        }

        return new CarCatalog(merged);
    }

    private static IEnumerable<CarInfo> ParseFile(string path, GameTitle game)
    {
        var json = File.ReadAllText(path).TrimStart('\uFEFF');
        using var doc = JsonDocument.Parse(json);

        // 结构 2：{ "fh6": { "1006": "2005 Ferrari FXX" }, "fh5": { … } }
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("fh6", out _))
        {
            foreach (var section in new[] { "fh4", "fh5", "fh6" })
            {
                if (!doc.RootElement.TryGetProperty(section, out var table) ||
                    table.ValueKind != JsonValueKind.Object) continue;

                var version = section.ToUpperInvariant();
                if (!game.Matches(version)) continue;

                foreach (var property in table.EnumerateObject())
                {
                    if (!int.TryParse(property.Name, out var id)) continue;
                    if (property.Value.ValueKind != JsonValueKind.String) continue;

                    var name = property.Value.GetString();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    yield return new CarInfo(id, string.Empty, name!, version);
                }
            }

            yield break;
        }

        // 结构 1：{ "247": { "model": ..., "name": ..., "version": ... } }
        if (doc.RootElement.ValueKind != JsonValueKind.Object) yield break;

        foreach (var property in doc.RootElement.EnumerateObject())
        {
            if (!int.TryParse(property.Name, out var id)) continue;
            if (property.Value.ValueKind != JsonValueKind.Object) continue;

            var model = Str(property.Value, "model") ?? string.Empty;
            var name = Str(property.Value, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;

            var version = Str(property.Value, "version");
            if (game != GameTitle.Unknown && !game.Matches(version)) continue;

            yield return new CarInfo(id, model, name!, version);
        }
    }

    /// <summary>遗留用户目录路径（仅用于旧版一次性平滑迁移，不再作为默认读写目录）。</summary>
    public static string UserDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FH6Manager");

    private static int _legacyMigrated;

    /// <summary>解析软件根目录：若当前位于发行包的「程序/」子目录且上级存在启动器或「数据/」，返回上级目录；否则返回程序目录。</summary>
    public static string ResolveAppRoot(string? baseDirectory = null)
    {
        var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory));
        if (string.Equals(Path.GetFileName(baseDir), "程序", StringComparison.OrdinalIgnoreCase))
        {
            var parent = Path.GetDirectoryName(baseDir);
            if (!string.IsNullOrEmpty(parent) &&
                (File.Exists(Path.Combine(parent, "启动 FH6 工具箱.exe")) ||
                 Directory.Exists(Path.Combine(parent, "数据"))))
            {
                return parent;
            }
        }

        return baseDir;
    }

    /// <summary>只读查找已存在的数据目录（绝不创建目录，不向上无条件爬 6 层误读无关目录）。</summary>
    public static IReadOnlyList<string> TryResolveExistingDataDirectories(string? baseDirectory = null)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddIfExists(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (Directory.Exists(full) && seen.Add(full))
                    dirs.Add(full);
            }
            catch (Exception) { /* 忽略非法路径 */ }
        }

        var env = Environment.GetEnvironmentVariable("FH6_CAR_IDS");
        if (!string.IsNullOrWhiteSpace(env))
            AddIfExists(Path.GetDirectoryName(env));

        var dataEnv = Environment.GetEnvironmentVariable("FH6_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataEnv))
            AddIfExists(dataEnv);

        var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory));
        AddIfExists(Path.Combine(baseDir, "数据"));
        AddIfExists(Path.Combine(baseDir, "data"));

        var parent = Path.GetDirectoryName(baseDir);
        if (!string.IsNullOrEmpty(parent))
            AddIfExists(Path.Combine(parent, "数据"));

        // 开发态：向上查找包含 FH6Manager.slnx 的仓库根目录及其同级 data/。
        var repoRoot = FindRepoRoot(baseDir);
        if (repoRoot is not null)
        {
            AddIfExists(Path.Combine(repoRoot, "data"));
            AddIfExists(Path.Combine(repoRoot, "数据"));
        }

        AddIfExists(baseDir);
        return dirs;
    }

    /// <summary>解析可写数据目录（写入在线更新车型表）：按 FH6_DATA_DIR → 软件 数据/ → 发行包上级 数据/ → 开发仓库 data/ → 创建 数据/。</summary>
    public static string ResolveWritableDataDirectory(string? baseDirectory = null)
    {
        var dataEnv = Environment.GetEnvironmentVariable("FH6_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataEnv) && Directory.Exists(dataEnv))
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataEnv));

        var baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory));

        var localZh = Path.Combine(baseDir, "数据");
        if (Directory.Exists(localZh)) return localZh;

        var parent = Path.GetDirectoryName(baseDir);
        if (!string.IsNullOrEmpty(parent))
        {
            var siblingZh = Path.Combine(parent, "数据");
            if (Directory.Exists(siblingZh)) return siblingZh;
        }

        var repoRoot = FindRepoRoot(baseDir);
        if (repoRoot is not null)
        {
            var repoData = Path.Combine(repoRoot, "data");
            if (Directory.Exists(repoData)) return repoData;
        }

        var localEn = Path.Combine(baseDir, "data");
        if (Directory.Exists(localEn)) return localEn;

        var fallback = Path.Combine(ResolveAppRoot(baseDir), "数据");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static string? FindRepoRoot(string startDir)
    {
        var current = new DirectoryInfo(startDir);
        for (var i = 0; i < 8 && current is not null; i++, current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "FH6Manager.slnx")))
                return current.FullName;
        }

        return null;
    }

    /// <summary>一次性旧表平滑回收：将历史 %LocalAppData%\FH6Manager\cars-gitee.json 迁回软件 数据/ 目录。</summary>
    private static void TryMigrateLegacyOnlineTableOnce()
    {
        if (Interlocked.Exchange(ref _legacyMigrated, 1) != 0) return;

        try
        {
            var legacyPath = Path.Combine(UserDataDirectory, "cars-gitee.json");
            if (!File.Exists(legacyPath)) return;

            var targetDir = ResolveWritableDataDirectory();
            var targetPath = Path.Combine(targetDir, "cars-gitee.json");
            if (!File.Exists(targetPath) ||
                File.GetLastWriteTimeUtc(legacyPath) > File.GetLastWriteTimeUtc(targetPath))
            {
                File.Copy(legacyPath, targetPath, overwrite: true);
            }

            try { File.Delete(legacyPath); } catch { /* 清理失败静默忽略 */ }
        }
        catch (Exception)
        {
            // 迁移失败静默忽略，不影响正常加载
        }
    }

    /// <summary>查找顺序：环境变量 → 软件 数据/data 目录 → 发行包上级 数据/ → 开发仓库 data/。</summary>
    public static CarCatalog LoadDefault(GameTitle game = GameTitle.FH6)
    {
        TryMigrateLegacyOnlineTableOnce();
        return LoadMerged(CandidatePaths().Distinct(StringComparer.OrdinalIgnoreCase), game);
    }

    public static IEnumerable<string> CandidatePaths()
    {
        foreach (var dir in CandidateDirectories())
        {
            yield return Path.Combine(dir, "car_ids.json");
            yield return Path.Combine(dir, "cars-gitee.json");
            yield return Path.Combine(dir, "cars.json");
        }
    }

    public static IEnumerable<string> CandidateDirectories() => TryResolveExistingDataDirectories();

    /// <summary>兼容旧接口：优先返回已有数据目录，不存在时回退至可写数据目录。</summary>
    public static string ResolveDataDirectory() => ResolveWritableDataDirectory();

    /// <summary>
    /// 统一命名风格为“年份 车名”：本地表里的 "Toyota 2000GT 69" → "1969 Toyota 2000GT"。
    /// 已经以四位年份开头的（在线表）保持不变。
    /// </summary>
    public static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return name;
        if (Regex.IsMatch(name, @"^\d{4} ")) return name;

        var match = Regex.Match(name, @"^(?<base>.+?) (?<yy>\d{2})$");
        if (!match.Success) return name;

        var yy = int.Parse(match.Groups["yy"].Value);
        var year = yy >= 50 ? 1900 + yy : 2000 + yy;
        return $"{year} {match.Groups["base"].Value}";
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
