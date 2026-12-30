using System.Text.Json;

namespace FH6Manager.Core.Cars;

public sealed record CarWidebodyWheelSpec(
    float FrontTrackOuter,
    float RearTrackOuter,
    int MaxFrontWidthMm,
    int MaxRearWidthMm);

public sealed record CarWheelSpec(
    int Id,
    string MediaName,
    int FrontTireWidthMm,
    int FrontTireAspect,
    float FrontWheelDiameterIn,
    int RearTireWidthMm,
    int RearTireAspect,
    float RearWheelDiameterIn,
    float FrontStockRideHeight,
    float RearStockRideHeight,
    bool IsOpenWheel,
    int StockMaxFrontWidthMm,
    int StockMaxRearWidthMm,
    IReadOnlyList<CarWidebodyWheelSpec> Kits)
{
    public float FrontTireWidthMeters => FrontTireWidthMm / 1000f;
    public float RearTireWidthMeters => RearTireWidthMm / 1000f;
    public float FrontRimRadiusMeters => FrontWheelDiameterIn * 0.0127f;
    public float RearRimRadiusMeters => RearWheelDiameterIn * 0.0127f;
    public float FrontOuterRadiusMeters => FrontRimRadiusMeters + FrontTireWidthMeters * (FrontTireAspect / 100f);
    public float RearOuterRadiusMeters => RearRimRadiusMeters + RearTireWidthMeters * (RearTireAspect / 100f);
}

/// <summary>
/// 离线权威车轮/轮胎规格表（源自 forzacardb.top GameDB 数据）：
/// 提供全量 FH6 车型的精确前后胎宽、扁平比、轮毂直径、原厂离地高度与宽体套件外轮距。
/// </summary>
public sealed class CarWheelSpecCatalog
{
    public const string FileName = "car_wheel_specs.json";

    private static readonly object CacheGate = new();
    private static CarWheelSpecCatalog? _cachedDefault;

    private readonly Dictionary<int, CarWheelSpec> _byId;
    private readonly Dictionary<string, CarWheelSpec> _byMedia;

    private CarWheelSpecCatalog(
        Dictionary<int, CarWheelSpec> byId,
        Dictionary<string, CarWheelSpec> byMedia)
    {
        _byId = byId;
        _byMedia = byMedia;
    }

    public static CarWheelSpecCatalog Empty { get; } = new(
        new Dictionary<int, CarWheelSpec>(),
        new Dictionary<string, CarWheelSpec>(StringComparer.OrdinalIgnoreCase));

    public int Count => _byId.Count;

    public bool TryGetById(int id, out CarWheelSpec spec) => _byId.TryGetValue(id, out spec!);

    public bool TryGetByMediaName(string mediaName, out CarWheelSpec spec)
    {
        if (string.IsNullOrWhiteSpace(mediaName))
        {
            spec = null!;
            return false;
        }

        return _byMedia.TryGetValue(mediaName.Trim(), out spec!);
    }

    public static void InvalidateCache()
    {
        lock (CacheGate)
            _cachedDefault = null;
    }

    public static CarWheelSpecCatalog LoadDefault()
    {
        lock (CacheGate)
        {
            if (_cachedDefault is not null)
                return _cachedDefault;

            foreach (var dir in CarCatalog.TryResolveExistingDataDirectories())
            {
                var path = Path.Combine(dir, FileName);
                if (!File.Exists(path)) continue;

                try
                {
                    var loaded = Load(path);
                    if (loaded.Count > 0)
                    {
                        _cachedDefault = loaded;
                        return loaded;
                    }
                }
                catch (Exception)
                {
                    // 单个损坏文件不阻断后续候选目录
                }
            }

            _cachedDefault = Empty;
            return Empty;
        }
    }

    public static CarWheelSpecCatalog Load(string path)
    {
        var json = File.ReadAllText(path).TrimStart('\uFEFF');
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("cars", out var carsEl) ||
            carsEl.ValueKind != JsonValueKind.Object)
        {
            return Empty;
        }

        var byId = new Dictionary<int, CarWheelSpec>();
        var byMedia = new Dictionary<string, CarWheelSpec>(StringComparer.OrdinalIgnoreCase);

        foreach (var prop in carsEl.EnumerateObject())
        {
            if (!int.TryParse(prop.Name, out var id) || id <= 0) continue;
            var obj = prop.Value;
            if (obj.ValueKind != JsonValueKind.Object) continue;

            var media = ReadString(obj, "media") ?? string.Empty;
            var fw = ReadInt(obj, "fw");
            var fa = ReadInt(obj, "fa");
            var fd = ReadFloat(obj, "fd");
            var rw = ReadInt(obj, "rw");
            var ra = ReadInt(obj, "ra");
            var rd = ReadFloat(obj, "rd");
            var frh = ReadFloat(obj, "frh");
            var rrh = ReadFloat(obj, "rrh");
            var ow = ReadBool(obj, "ow");
            var sfw = ReadInt(obj, "sfw");
            var srw = ReadInt(obj, "srw");

            var kits = new List<CarWidebodyWheelSpec>();
            if (obj.TryGetProperty("kits", out var kitsEl) && kitsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var kEl in kitsEl.EnumerateArray())
                {
                    if (kEl.ValueKind != JsonValueKind.Object) continue;
                    kits.Add(new CarWidebodyWheelSpec(
                        FrontTrackOuter: ReadFloat(kEl, "ft"),
                        RearTrackOuter: ReadFloat(kEl, "rt"),
                        MaxFrontWidthMm: ReadInt(kEl, "fw"),
                        MaxRearWidthMm: ReadInt(kEl, "rw")));
                }
            }

            var spec = new CarWheelSpec(
                Id: id,
                MediaName: media,
                FrontTireWidthMm: fw,
                FrontTireAspect: fa,
                FrontWheelDiameterIn: fd,
                RearTireWidthMm: rw,
                RearTireAspect: ra,
                RearWheelDiameterIn: rd,
                FrontStockRideHeight: frh,
                RearStockRideHeight: rrh,
                IsOpenWheel: ow,
                StockMaxFrontWidthMm: sfw,
                StockMaxRearWidthMm: srw,
                Kits: kits);

            byId[id] = spec;
            if (!string.IsNullOrWhiteSpace(media))
                byMedia[media] = spec;
        }

        return new CarWheelSpecCatalog(byId, byMedia);
    }

    private static string? ReadString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int ReadInt(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var iv)) return iv;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var dv)) return (int)Math.Round(dv);
        return 0;
    }

    private static float ReadFloat(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var v)) return 0f;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var dv)) return (float)dv;
        return 0f;
    }

    private static bool ReadBool(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.True;
}
