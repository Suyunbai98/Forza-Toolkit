using System.Text.Json;

namespace FH6Manager.Core.Cars;

public sealed record CarInfo(int Id, string Model, string Name, string? Version);

/// <summary>车号 → 车型名 对照表（data/car_ids.json，社区维护，968 条）。</summary>
public sealed class CarCatalog
{
    private readonly IReadOnlyDictionary<int, CarInfo> _cars;

    private CarCatalog(IReadOnlyDictionary<int, CarInfo> cars) => _cars = cars;

    public static CarCatalog Empty { get; } = new(new Dictionary<int, CarInfo>());

    public int Count => _cars.Count;

    public bool TryGet(int id, out CarInfo car) => _cars.TryGetValue(id, out car!);

    public string DisplayName(int id) => _cars.TryGetValue(id, out var car) ? car.Name : $"Car #{id}";

    public static CarCatalog Load(string path)
    {
        var json = File.ReadAllText(path).TrimStart('\uFEFF');
        using var doc = JsonDocument.Parse(json);

        var cars = new Dictionary<int, CarInfo>(doc.RootElement.GetPropertyCount());
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            if (!int.TryParse(property.Name, out var id)) continue;
            if (property.Value.ValueKind != JsonValueKind.Object) continue;

            var model = Str(property.Value, "model") ?? string.Empty;
            var name = Str(property.Value, "name");
            if (string.IsNullOrWhiteSpace(name)) continue;

            cars[id] = new CarInfo(id, model, name, Str(property.Value, "version"));
        }

        return new CarCatalog(cars);
    }

    /// <summary>查找顺序：环境变量 FH6_CAR_IDS → 程序目录 data/car_ids.json → 仓库 data/car_ids.json。</summary>
    public static CarCatalog LoadDefault()
    {
        foreach (var path in CandidatePaths())
        {
            try
            {
                if (File.Exists(path)) return Load(path);
            }
            catch (Exception)
            {
                // 忽略损坏的表，继续尝试下一个
            }
        }

        return Empty;
    }

    public static IEnumerable<string> CandidatePaths()
    {
        var env = Environment.GetEnvironmentVariable("FH6_CAR_IDS");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;

        yield return Path.Combine(AppContext.BaseDirectory, "data", "car_ids.json");
        yield return Path.Combine(AppContext.BaseDirectory, "car_ids.json");

        // 开发期：从 bin 目录回溯到仓库根部
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            yield return Path.Combine(dir.FullName, "data", "car_ids.json");
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
