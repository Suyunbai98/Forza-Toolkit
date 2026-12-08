using FH6Manager.Core.Save;

namespace FH6Manager.Core.Telemetry;

/// <summary>按明确的游戏类型选择解析器；未支持的游戏不会静默套用其它偏移。</summary>
public static class TelemetryParsers
{
    public static FH6TelemetryParser FH6 { get; } = new();

    public static FH5TelemetryParser FH5 { get; } = new();

    public static bool TryGet(GameTitle game, out ITelemetryParser parser)
    {
        switch (game)
        {
            case GameTitle.FH5:
                parser = FH5;
                return true;
            case GameTitle.FH6:
                parser = FH6;
                return true;
            default:
                parser = null!;
                return false;
        }
    }

    public static ITelemetryParser? Get(GameTitle game) =>
        TryGet(game, out var parser) ? parser : null;
}
