using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FH6Manager.Core.Cars;

public sealed record DrsCarEntry(
    [property: JsonPropertyName("id")] int CarId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("thresholdKmh")] float ThresholdKmh);

/// <summary>支持 DRS 的车辆名单（车号 + 车名双核对）。</summary>
public static class DrsCars
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static IReadOnlyList<DrsCarEntry> All { get; } = Load();

    public static bool TryMatch(int carId, string? catalogName, out DrsCarEntry entry)
    {
        entry = All.FirstOrDefault(c => c.CarId == carId)!;
        if (entry is null) return false;

        if (string.IsNullOrWhiteSpace(catalogName)) return false;
        return NameMatches(entry.Name, catalogName);
    }

    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        var text = name.ToLowerInvariant();
        text = Regex.Replace(text, @"[^a-z0-9]+", " ").Trim();
        text = Regex.Replace(text, @"^\d{4}\s+", "");
        text = Regex.Replace(text, @"\s+\d{2}$", "");
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    public static bool NameMatches(string a, string b) =>
        NormalizeName(a).Equals(NormalizeName(b), StringComparison.Ordinal);

    private static IReadOnlyList<DrsCarEntry> Load()
    {
        try
        {
            string? path = null;
            foreach (var dir in CarCatalog.TryResolveExistingDataDirectories())
            {
                var candidate = Path.Combine(dir, "drs-cars.json");
                if (File.Exists(candidate))
                {
                    path = candidate;
                    break;
                }
            }

            if (path is null) return Defaults();

            var json = File.ReadAllText(path);
            var entries = JsonSerializer.Deserialize<List<DrsCarEntry>>(json, Options);
            return entries is { Count: > 0 } ? entries : Defaults();
        }
        catch (Exception)
        {
            return Defaults();
        }
    }

    private static IReadOnlyList<DrsCarEntry> Defaults() =>
    [
        new DrsCarEntry(3781, "Porsche 911 GT3 RS 23", 200),
        new DrsCarEntry(4232, "Porsche Cayman GT3 WTAC 05", 200),
        new DrsCarEntry(4270, "Ford Mustang GTD 25", 200),
        new DrsCarEntry(4118, "McLaren W1 25", 250),
    ];
}
