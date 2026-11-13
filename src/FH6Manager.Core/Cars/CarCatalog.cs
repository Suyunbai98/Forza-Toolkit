using System.Text.Json;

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

    public static CarCatalog Load(string path) => LoadMerged([path]);

    public static CarCatalog LoadMerged(IEnumerable<string> paths)
    {
        var merged = new Dictionary<int, CarInfo>();

        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;

            try
            {
                foreach (var car in ParseFile(path))
                {
                    if (!merged.TryGetValue(car.Id, out var existing))
                    {
                        merged[car.Id] = car;
                        continue;
                    }

                    // 有 model 的条目优先，另一份仅补齐
                    if (string.IsNullOrWhiteSpace(existing.Model) && !string.IsNullOrWhiteSpace(car.Model))
                        merged[car.Id] = car;
                }
            }
            catch (Exception)
            {
                // 单个数据源损坏不影响其它来源
            }
        }

        return new CarCatalog(merged);
    }

    private static IEnumerable<CarInfo> ParseFile(string path)
    {
        var json = File.ReadAllText(path).TrimStart('\uFEFF');
        using var doc = JsonDocument.Parse(json);

        // 结构 2：{ "fh6": { "1006": "2005 Ferrari FXX" } }
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("fh6", out var fh6) &&
            fh6.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in fh6.EnumerateObject())
            {
                if (!int.TryParse(property.Name, out var id)) continue;
                if (property.Value.ValueKind != JsonValueKind.String) continue;

                var name = property.Value.GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;

                yield return new CarInfo(id, string.Empty, name!, "FH6");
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

            yield return new CarInfo(id, model, name!, Str(property.Value, "version"));
        }
    }

    /// <summary>查找顺序：环境变量 → 程序目录 → 仓库 data 目录（两份表都读）。</summary>
    public static CarCatalog LoadDefault() => LoadMerged(CandidatePaths().Distinct());

    public static IEnumerable<string> CandidatePaths()
    {
        foreach (var dir in CandidateDirectories())
        {
            yield return Path.Combine(dir, "car_ids.json");
            yield return Path.Combine(dir, "cars-gitee.json");
            yield return Path.Combine(dir, "cars.json");
        }
    }

    public static IEnumerable<string> CandidateDirectories()
    {
        var env = Environment.GetEnvironmentVariable("FH6_CAR_IDS");
        if (!string.IsNullOrWhiteSpace(env))
        {
            var dir = Path.GetDirectoryName(env);
            if (!string.IsNullOrWhiteSpace(dir)) yield return dir;
        }

        yield return Path.Combine(AppContext.BaseDirectory, "data");
        yield return AppContext.BaseDirectory;

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
            yield return Path.Combine(current.FullName, "data");
    }

    /// <summary>写车型表的位置：优先仓库 data，其次程序目录 data。</summary>
    public static string ResolveDataDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, "data");
            if (Directory.Exists(candidate)) return candidate;
        }

        var fallback = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
