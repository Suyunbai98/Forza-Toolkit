using System.Globalization;

namespace FH6Manager.Core.Save;

/// <summary>
/// 容器目录名的解析结果。文件名规则（实测）：
///   Tuning_4198_20261019051009
///   Livery_2175_20261018175530
///   BaseLivery_0295_m5_20261018152825
///   SoulBoundLivery_2544_20261020153934
///   User_901F5D2EBA854[_Backup]
///   Estate_b911146b-f8e3-4087-aa1c-4768afd6e1fc
///   SaveVersion / InputTranslationManager_<id>
/// </summary>
public sealed record ContainerName(
    string Raw,
    string Type,
    ContainerKind Kind,
    int? CarOrdinal,
    string? Slot,
    DateTimeOffset? CreatedAt,
    string? OwnerId,
    string? Guid,
    string? Suffix)
{
    private static readonly (string Type, ContainerKind Kind)[] KnownTypes =
    [
        ("SoulBoundLivery", ContainerKind.SoulBoundLivery),
        ("InputTranslationManager", ContainerKind.InputTranslation),
        ("BaseLivery", ContainerKind.BaseLivery),
        ("SaveVersion", ContainerKind.SaveVersion),
        ("Livery", ContainerKind.Livery),
        ("Tuning", ContainerKind.Tuning),
        ("Estate", ContainerKind.Estate),
        ("User", ContainerKind.Profile),
    ];

    public static ContainerName Parse(string raw)
    {
        raw = raw.Trim();

        var (type, kind) = ResolveType(raw);
        var rest = raw.Length > type.Length ? raw[type.Length..].TrimStart('_') : string.Empty;
        var tokens = rest.Length == 0 ? [] : rest.Split('_', StringSplitOptions.RemoveEmptyEntries);

        int? car = null;
        string? slot = null;
        DateTimeOffset? created = null;
        string? owner = null;
        string? guid = null;
        string? suffix = null;

        switch (kind)
        {
            case ContainerKind.Tuning:
            case ContainerKind.Livery:
            case ContainerKind.SoulBoundLivery:
                if (tokens.Length > 0) car = ParseInt(tokens[0]);
                if (tokens.Length > 1) created = ParseTimestamp(tokens[1]);
                if (tokens.Length > 2) suffix = string.Join('_', tokens[2..]);
                break;

            case ContainerKind.BaseLivery:
                if (tokens.Length > 0) car = ParseInt(tokens[0]);
                if (tokens.Length > 1)
                {
                    // m<slot> = 玩家涂装槽位；u... = 其它变体
                    if (tokens[1].StartsWith('m') && int.TryParse(tokens[1][1..], out var slotNo)) slot = "m" + slotNo.ToString(CultureInfo.InvariantCulture);
                    else slot = tokens[1];
                }
                if (tokens.Length > 2) created = ParseTimestamp(tokens[2]);
                if (tokens.Length > 3) suffix = string.Join('_', tokens[3..]);
                break;

            case ContainerKind.Profile:
                if (tokens.Length > 0) owner = tokens[0];
                if (tokens.Length > 1) suffix = string.Join('_', tokens[1..]);
                break;

            case ContainerKind.Estate:
                if (tokens.Length > 0 && System.Guid.TryParse(tokens[0], out _)) guid = tokens[0];
                if (tokens.Length > 1) suffix = string.Join('_', tokens[1..]);
                break;

            case ContainerKind.InputTranslation:
                if (tokens.Length > 0) owner = tokens[0];
                break;

            case ContainerKind.SaveVersion:
            case ContainerKind.Unknown:
                if (tokens.Length > 0) suffix = string.Join('_', tokens);
                break;
        }

        return new ContainerName(raw, type, kind, car, slot, created, owner, guid, suffix);
    }

    private static (string Type, ContainerKind Kind) ResolveType(string raw)
    {
        foreach (var (type, kind) in KnownTypes)
        {
            if (raw.Equals(type, StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith(type + "_", StringComparison.OrdinalIgnoreCase))
                return (type, kind);
        }

        var first = raw.Split('_', 2)[0];
        return (first, ContainerKind.Unknown);
    }

    private static int? ParseInt(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static DateTimeOffset? ParseTimestamp(string s)
    {
        if (s.Length != 14) return null;
        return DateTimeOffset.TryParseExact(s, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var dt) ? dt : null;
    }
}
