using System.Buffers.Binary;

namespace FH6Manager.Core.Codecs;

/// <summary>
/// 调校容器载荷（实测）：
///   u16 version(=0x0103) | u32 carOrdinal | u32 a | u32 b | 定长记录（int32 部件/升级 ID + float32 参数）
/// 明文，无加密。字段语义待 M3 通过“受控扰动差分”确定。
/// </summary>
public sealed record TuningDocument(
    byte Version,
    byte Variant,
    int CarOrdinal,
    uint A,
    uint B,
    int BodyBytes,
    int NegativeOnes,
    int PlausibleFloats,
    IReadOnlyList<string> Warnings);

public static class TuningCodec
{
    public const string PayloadFileName = "Data";
    public const byte ExpectedVersion = 3;
    public const int HeaderBytes = 14;

    public static TuningDocument Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderBytes)
            throw new FormatException($"tuning payload too short ({data.Length})");

        // 实测首字节=3（版本），次字节=0/1（变体/标志），随后是 u32 carOrdinal
        var version = data[0];
        var variant = data[1];
        var car = BinaryPrimitives.ReadInt32LittleEndian(data[2..]);
        var a = BinaryPrimitives.ReadUInt32LittleEndian(data[6..]);
        var b = BinaryPrimitives.ReadUInt32LittleEndian(data[10..]);
        var body = data[HeaderBytes..];

        var warnings = new List<string>();
        if (version != ExpectedVersion) warnings.Add($"unexpected version {version}");

        var negativeOnes = 0;
        for (var i = 0; i + 4 <= body.Length; i += 4)
            if (BinaryPrimitives.ReadInt32LittleEndian(body[i..]) == -1) negativeOnes++;

        var plausible = 0;
        for (var i = 0; i + 4 <= body.Length; i += 4)
        {
            var f = BinaryPrimitives.ReadSingleLittleEndian(body[i..]);
            if (float.IsFinite(f) && Math.Abs(f) >= 1e-4f && Math.Abs(f) <= 1e4f) plausible++;
        }

        return new TuningDocument(version, variant, car, a, b, body.Length, negativeOnes, plausible, warnings);
    }
}
