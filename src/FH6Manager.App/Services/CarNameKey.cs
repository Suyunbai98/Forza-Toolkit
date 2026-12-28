namespace FH6Manager.App.Services;

/// <summary>车型名排序键与品牌提取。</summary>
public static class CarNameKey
{
    public const string UnknownBrand = "未知车型";

    /// <summary>Forza 车型表中的多词品牌（按长度降序优先前缀匹配）。</summary>
    private static readonly string[] MultiWordBrands =
    [
        "Casey Currie Motorsports",
        "Gordon Murray Automotive",
        "AMG Transport Dynamics",
        "Funco Motorsports",
        "Forsberg Racing",
        "Fast & Furious",
        "Formula Drift",
        "Aston Martin",
        "Local Motors",
        "Alumi Craft",
        "Meyers Manx",
        "RJ Anderson",
        "Sierra Cars",
        "Alfa Romeo",
        "Auto Union",
        "Hot Wheels",
        "Land Rover",
        "De Tomaso",
        "Extreme E",
        "Lynk & Co",
    ];

    public static string StripYear(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length < 5) return name ?? string.Empty;
        if (name[4] != ' ') return name;

        for (var i = 0; i < 4; i++)
            if (!char.IsAsciiDigit(name[i])) return name;

        return name[5..];
    }

    /// <summary>
    /// 从车型全称提取品牌名：先去掉开头四位年份与可选赛车号（如 "#55 "），再匹配已知多词品牌，
    /// 否则回退到首个空白分隔词；未识别车号统一归入「未知车型」。
    /// </summary>
    public static string ExtractBrand(string? carName)
    {
        if (string.IsNullOrWhiteSpace(carName)) return UnknownBrand;

        var s = carName.Trim();
        if (IsUnknownPlaceholder(s)) return UnknownBrand;

        s = StripYear(s).TrimStart();
        s = StripLeadingRaceNumber(s);
        if (s.Length == 0 || IsUnknownPlaceholder(s)) return UnknownBrand;

        // 少数在线表省略了法拉利厂牌前缀的经典车型
        if (HasWordPrefix(s, "Enzo Ferrari") || HasWordPrefix(s, "LaFerrari"))
            return "Ferrari";

        foreach (var brand in MultiWordBrands)
        {
            if (HasWordPrefix(s, brand))
                return brand;
        }

        var space = s.IndexOf(' ');
        return space > 0 ? s[..space] : s;
    }

    private static bool IsUnknownPlaceholder(string s) =>
        s.Equals(UnknownBrand, StringComparison.Ordinal) ||
        s.StartsWith("Car #", StringComparison.OrdinalIgnoreCase) ||
        s.StartsWith("车号", StringComparison.Ordinal);

    private static string StripLeadingRaceNumber(string s)
    {
        while (s.StartsWith('#'))
        {
            var space = s.IndexOf(' ');
            if (space < 0) return string.Empty;
            s = s[(space + 1)..].TrimStart();
        }

        return s;
    }

    private static bool HasWordPrefix(string text, string prefix) =>
        text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        (text.Length == prefix.Length || text[prefix.Length] == ' ');
}
