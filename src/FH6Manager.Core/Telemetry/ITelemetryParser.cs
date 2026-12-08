using FH6Manager.Core.Save;

namespace FH6Manager.Core.Telemetry;

/// <summary>某个游戏版本的遥测包解析器。调用方必须先明确游戏，再选择解析器。</summary>
public interface ITelemetryParser
{
    GameTitle Game { get; }

    int PacketSize { get; }

    /// <summary>
    /// 解析一个 UDP 包。长度不足返回 false；长度大于预期时仍解析但标记为 Incomplete。
    /// 解析成功时 error 为 null。
    /// </summary>
    bool TryParse(ReadOnlySpan<byte> datagram, out TelemetryPacket packet, out string? error);
}
