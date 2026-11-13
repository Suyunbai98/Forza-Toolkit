namespace FH6Manager.Core.Save;

public enum GameTitle
{
    Unknown = 0,
    FH4,
    FH5,
    FH6,
}

public static class GameTitleExtensions
{
    public static string DisplayName(this GameTitle game) => game switch
    {
        GameTitle.FH4 => "FH4",
        GameTitle.FH5 => "FH5",
        GameTitle.FH6 => "FH6",
        _ => "未知",
    };

    /// <summary>车表的 version 字段是“游戏”列表，例如 "FH5, FH6"。</summary>
    public static bool Matches(this GameTitle game, string? version)
    {
        if (game == GameTitle.Unknown) return true;
        if (string.IsNullOrWhiteSpace(version)) return false;
        return version.Contains(game.DisplayName(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>从 AUMID / 包名 / 路径里识别存档所属游戏。</summary>
    public static GameTitle Detect(string? aumid, string? extra = null)
    {
        var text = (aumid ?? string.Empty) + "|" + (extra ?? string.Empty);
        if (text.Contains("forzahorizon6", StringComparison.OrdinalIgnoreCase)) return GameTitle.FH6;
        if (text.Contains("forzahorizon5", StringComparison.OrdinalIgnoreCase)) return GameTitle.FH5;
        if (text.Contains("forzahorizon4", StringComparison.OrdinalIgnoreCase)) return GameTitle.FH4;
        return GameTitle.Unknown;
    }
}
