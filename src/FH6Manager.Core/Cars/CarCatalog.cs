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
                        continue;
                    }

                    // 命名优先取在线表（无 model 字段），model/version 取本地表
                    var name = string.IsNullOrWhiteSpace(car.Model) && !string.IsNullOrWhiteSpace(existing.Model)
                        ? car.Name
                        : existing.Name;

                    var model = !string.IsNullOrWhiteSpace(existing.Model) ? existing.Model : car.Model;
                    var version = !string.IsNullOrWhiteSpace(existing.Version) ? existing.Version : car.Version;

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

    /// <summary>查找顺序：环境变量 → 程序目录 → 仓库 data 目录（两份表都读）。</summary>
    public static CarCatalog LoadDefault(GameTitle game = GameTitle.FH6) =>
        LoadMerged(CandidatePaths().Distinct(), game);

    public static IEnumerable<string> CandidatePaths()
    {
        foreach (var dir in CandidateDirectories())
        {
            yield return Path.Combine(dir, "car_ids.json");
            yield return Path.Combine(dir, "cars-gitee.json");
            yield return Path.Combine(dir, "cars.json");
        }
    }

    private static readonly string[] DataFolderNames = ["data", "数据"];

    public static IEnumerable<string> CandidateDirectories()
    {
        var env = Environment.GetEnvironmentVariable("FH6_CAR_IDS");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var dir = Path.GetDirectoryName(env);
            if (!string.IsNullOrWhiteSpace(dir)) yield return dir;
        }

        var dataEnv = Environment.GetEnvironmentVariable("FH6_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataEnv) && Directory.Exists(dataEnv))
            yield return dataEnv;

        yield return AppContext.BaseDirectory;

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            foreach (var name in DataFolderNames)
                yield return Path.Combine(current.FullName, name);
        }
    }

    /// <summary>写车型表的位置：优先仓库 data，其次程序目录 data。</summary>
    public static string ResolveDataDirectory()
    {
        var dataEnv = Environment.GetEnvironmentVariable("FH6_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(dataEnv) && Directory.Exists(dataEnv))
            return dataEnv;

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            foreach (var name in DataFolderNames)
            {
                var candidate = Path.Combine(current.FullName, name);
                if (Directory.Exists(candidate)) return candidate;
            }
        }

        var fallback = Path.Combine(AppContext.BaseDirectory, "数据");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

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
