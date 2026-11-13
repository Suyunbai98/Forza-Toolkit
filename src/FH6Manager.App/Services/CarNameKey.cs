namespace FH6Manager.App.Services;

/// <summary>车型名排序键：去掉开头的四位年份（"1982 Lancia 037" → "Lancia 037"）。</summary>
public static class CarNameKey
{
    public static string StripYear(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length < 5) return name ?? string.Empty;
        if (name[4] != ' ') return name;

        for (var i = 0; i < 4; i++)
            if (!char.IsAsciiDigit(name[i])) return name;

        return name[5..];
    }
}
