using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FH6Manager.Core.IO;

namespace FH6Manager.Core.Codecs;

/// <summary>涂装文件外层信封（u32 压缩长度 + u32 解压长度 + zlib）。</summary>
public sealed record LiveryEnvelope(uint CompressedLength, uint UncompressedLength, byte[] Payload);

/// <summary>载荷中出现的 4 字符小写标签（section tag，值类型消除对象头开销）。</summary>
public readonly record struct LiveryTag(string Tag, int Offset, uint Value, int GapToNext);

/// <summary>载荷头部 26 字节（实测，所有涂装一致）。</summary>
public sealed record LiveryHeader(
    uint Version,
    uint Flags1,
    uint Flags2,
    int? CarOrdinal,
    uint Count)
{
    public const int Size = 26;
}

/// <summary>
/// 涂装载荷（实测）：
///   文件：u32 压缩长度 | u32 解压长度 | zlib 流（无加密）
///   载荷：'vlrc' | u32 version | u32 | u32 | u32 carOrdinal | u32 count | u16 0
///         | section 标签流（标签后跟 u32 值，语义待定：不是简单的长度）
/// M0 只保证“信封 + 头部”可靠解析；section 语义留到 M4 用受控扰动实验确定。
/// </summary>
public sealed record LiveryDocument(
    LiveryHeader Header,
    IReadOnlyList<LiveryTag> Tags,
    byte[] Payload,
    IReadOnlyList<string> Warnings);

public static class LiveryCodec
{
    public const string Magic = "vlrc";
    public const string PayloadFileName = "C_livery";

    /// <summary>zlib 解压载荷的硬上限（32 MB）。</summary>
    public const uint MaxPayloadBytes = 32u * 1024 * 1024;

    /// <summary>单载荷扫描标签数的硬上限（防连续小写字母触发内存放大）。</summary>
    public const int MaxSectionTags = 16_384;

    public static bool TryDecodeEnvelope(ReadOnlySpan<byte> file, out LiveryEnvelope? envelope, out string? error)
    {
        envelope = null;
        error = null;

        if (file.Length < 8)
        {
            error = "file shorter than 8 bytes";
            return false;
        }

        var compressed = BinaryPrimitives.ReadUInt32LittleEndian(file);
        var uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(file[4..]);

        if (compressed == 0 || compressed > 64 * 1024 * 1024 || 8L + compressed > file.Length)
        {
            error = $"implausible compressed length {compressed} (file {file.Length})";
            return false;
        }

        if (uncompressed > MaxPayloadBytes)
        {
            error = $"implausible uncompressed length {uncompressed} (limit {MaxPayloadBytes})";
            return false;
        }

        try
        {
            using var input = new MemoryStream(file[8..(8 + (int)compressed)].ToArray(), writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream((int)Math.Min(uncompressed, 8u * 1024 * 1024));

            // zlib 解压按声明长度限流（绝不超过 MaxPayloadBytes），超限立即中断。
            BoundedStreamCopier.Copy(zlib, output, Math.Min(uncompressed, MaxPayloadBytes), "C_livery 解压");
            var payload = output.ToArray();

            if (payload.Length != uncompressed)
            {
                error = $"uncompressed length mismatch: header {uncompressed}, actual {payload.Length}";
                return false;
            }

            envelope = new LiveryEnvelope(compressed, uncompressed, payload);
            return true;
        }
        catch (Exception ex)
        {
            error = "zlib: " + ex.Message;
            return false;
        }
    }

    public static byte[] EncodeEnvelope(ReadOnlySpan<byte> payload)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
            zlib.Write(payload);

        var bytes = compressed.ToArray();
        var file = new byte[8 + bytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(file, (uint)bytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)payload.Length);
        bytes.CopyTo(file, 8);
        return file;
    }

    /// <summary>零标签分配地解析 26 字节 vlrc 头部。</summary>
    public static LiveryHeader ParseHeader(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < LiveryHeader.Size)
            throw new FormatException($"payload too short ({payload.Length})");

        if (payload[0] != (byte)'v' || payload[1] != (byte)'l' ||
            payload[2] != (byte)'r' || payload[3] != (byte)'c')
            throw new FormatException($"bad magic '{Encoding.ASCII.GetString(payload[..4])}'");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..]);
        var flags1 = BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]);
        var flags2 = BinaryPrimitives.ReadUInt32LittleEndian(payload[12..]);
        var car = BinaryPrimitives.ReadInt32LittleEndian(payload[16..]);
        var count = BinaryPrimitives.ReadUInt32LittleEndian(payload[20..]);

        return new LiveryHeader(version, flags1, flags2, car is > 0 and < 100_000 ? car : null, count);
    }

    public static LiveryDocument Parse(ReadOnlySpan<byte> payload)
    {
        var header = ParseHeader(payload);

        // 标签索引：位置 + 其后 u32 + 到下一个标签的间距（受 MaxSectionTags 硬上限保护）
        var truncated = false;
        var positions = new List<int>();
        for (var i = LiveryHeader.Size; i + 8 <= payload.Length; i++)
        {
            if (!IsTag(payload.Slice(i, 4))) continue;
            if (positions.Count >= MaxSectionTags)
            {
                truncated = true;
                break;
            }
            positions.Add(i);
        }

        var tags = new List<LiveryTag>(positions.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            var at = positions[i];
            var next = i + 1 < positions.Count ? positions[i + 1] : payload.Length;
            tags.Add(new LiveryTag(
                Encoding.ASCII.GetString(payload.Slice(at, 4)),
                at,
                BinaryPrimitives.ReadUInt32LittleEndian(payload[(at + 4)..]),
                next - at));
        }

        var warnings = new List<string>();
        if (header.Version is 0 or > 16) warnings.Add($"unexpected vlrc version {header.Version}");
        if (tags.Count == 0) warnings.Add("no section tags found");
        if (truncated) warnings.Add($"section tag count exceeded limit ({MaxSectionTags}), truncated");

        return new LiveryDocument(header, tags, payload.ToArray(), warnings);
    }

    public static bool IsTag(ReadOnlySpan<byte> tag)
    {
        foreach (var b in tag)
            if (b is < (byte)'a' or > (byte)'z') return false;
        return true;
    }
}
