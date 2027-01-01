using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace FH6Manager.Render.Containers;

public sealed record GrubMetadataItem(string Tag, int EntryOffset, ushort Packed, ushort RelOffset, int PayloadOffset, int PayloadSize);

public sealed class GrubBlob
{
    public required string Tag { get; init; }
    public required byte VersionMajor { get; init; }
    public required byte VersionMinor { get; init; }
    public required ushort MetaCount { get; init; }
    public required uint MetaOffset { get; init; }
    public required uint DataOffset { get; init; }
    public required uint DataSize { get; init; }
    public required IReadOnlyList<GrubMetadataItem> Metadata { get; init; }

    public string VersionText => $"{VersionMajor}.{VersionMinor}";

    public ReadOnlySpan<byte> GetDataSpan(ReadOnlySpan<byte> container) =>
        container.Slice((int)DataOffset, (int)DataSize);

    public string? TryGetName(ReadOnlySpan<byte> container)
    {
        foreach (var m in Metadata)
        {
            if (m.Tag != "Name") continue;
            if (m.PayloadOffset < 0 || m.PayloadSize <= 0 || m.PayloadOffset + m.PayloadSize > container.Length)
                return null;
            return Encoding.ASCII.GetString(container.Slice(m.PayloadOffset, m.PayloadSize)).TrimEnd('\0');
        }

        return null;
    }

    public uint? TryGetId(ReadOnlySpan<byte> container)
    {
        foreach (var m in Metadata)
        {
            if (m.Tag != "Id  ") continue;
            if (m.PayloadOffset < 0 || m.PayloadSize < 4 || m.PayloadOffset + 4 > container.Length)
                return null;
            return BinaryPrimitives.ReadUInt32LittleEndian(container.Slice(m.PayloadOffset, 4));
        }

        return null;
    }

    public (Vector3 Min, Vector3 Max)? TryGetBoundingBox(ReadOnlySpan<byte> container)
    {
        foreach (var m in Metadata)
        {
            if (m.Tag != "BBox") continue;
            if (m.PayloadOffset < 0 || m.PayloadSize < 24 || m.PayloadOffset + 24 > container.Length)
                return null;

            var s = container.Slice(m.PayloadOffset, 24);
            var min = new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(s[0..]),
                BinaryPrimitives.ReadSingleLittleEndian(s[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(s[8..]));
            var max = new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(s[12..]),
                BinaryPrimitives.ReadSingleLittleEndian(s[16..]),
                BinaryPrimitives.ReadSingleLittleEndian(s[20..]));
            return (min, max);
        }

        return null;
    }
}

/// <summary>
/// 通用 Forza "burG" (Grub) 容器解析器：用于 .modelbin / .swatchbin / .materialbin 等。
/// 注意：元数据载荷偏移相对当前 8 字节元数据条目自身起点（payloadOffset = entryOffset + relOffset）。
/// </summary>
public sealed class GrubContainer
{
    public const int HeaderBytes = 20;
    public const int BlobRecordBytes = 24;
    public const int MaxBlobMetadataCount = 512;
    public const int MaxTotalMetadataCount = 500_000;

    private readonly byte[] _data;

    public byte VersionMajor { get; }
    public byte VersionMinor { get; }
    public uint HeaderSize { get; }
    public uint TotalSize { get; }
    public IReadOnlyList<GrubBlob> Blobs { get; }

    public ReadOnlySpan<byte> RawData => _data;

    private GrubContainer(
        byte[] data,
        byte versionMajor,
        byte versionMinor,
        uint headerSize,
        uint totalSize,
        IReadOnlyList<GrubBlob> blobs)
    {
        _data = data;
        VersionMajor = versionMajor;
        VersionMinor = versionMinor;
        HeaderSize = headerSize;
        TotalSize = totalSize;
        Blobs = blobs;
    }

    public static bool IsGrub(ReadOnlySpan<byte> data) =>
        data.Length >= HeaderBytes && data[..4].SequenceEqual("burG"u8);

    public static GrubContainer Parse(byte[] data)
    {
        if (!IsGrub(data))
            throw new FormatException("Not a valid burG/Grub container.");

        var verMaj = data[4];
        var verMin = data[5];
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8, 4));
        var totalSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12, 4));
        var blobCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16, 4));

        if (totalSize > (uint)data.Length)
            throw new FormatException($"Truncated burG container: declared {totalSize}, actual {data.Length}.");

        var tableEnd = (long)HeaderBytes + blobCount * BlobRecordBytes;
        if (blobCount > 100_000 || tableEnd > data.Length)
            throw new FormatException($"Invalid burG blob count: {blobCount}.");

        var blobs = new List<GrubBlob>((int)blobCount);
        long totalMeta = 0;
        for (var i = 0; i < blobCount; i++)
        {
            var off = HeaderBytes + i * BlobRecordBytes;
            var tag = ReadReversedTag(data.AsSpan(off, 4));
            var bMaj = data[off + 4];
            var bMin = data[off + 5];
            var metaCount = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(off + 6, 2));
            var metaOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 8, 4));
            var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 12, 4));
            var dataSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 16, 4));

            if ((long)dataOffset + dataSize > data.Length)
                throw new FormatException($"Blob [{i}] '{tag}' data out of bounds ({dataOffset}+{dataSize} > {data.Length}).");

            if (metaCount > MaxBlobMetadataCount)
                throw new FormatException($"Blob [{i}] '{tag}' metadata count {metaCount} exceeds limit {MaxBlobMetadataCount}.");

            totalMeta += metaCount;
            if (totalMeta > MaxTotalMetadataCount)
                throw new FormatException($"Total burG metadata count {totalMeta} exceeds limit {MaxTotalMetadataCount}.");

            var metas = new List<GrubMetadataItem>(metaCount);
            if (metaCount > 0)
            {
                if ((long)metaOffset + metaCount * 8 > data.Length)
                    throw new FormatException($"Blob [{i}] '{tag}' metadata out of bounds.");

                for (var m = 0; m < metaCount; m++)
                {
                    var mp = (int)metaOffset + m * 8;
                    var mTag = ReadReversedTag(data.AsSpan(mp, 4));
                    var packed = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(mp + 4, 2));
                    var relOffset = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(mp + 6, 2));
                    var payloadSize = packed >> 4;
                    var payloadOffset = mp + relOffset;
                    metas.Add(new GrubMetadataItem(mTag, mp, packed, relOffset, payloadOffset, payloadSize));
                }
            }

            blobs.Add(new GrubBlob
            {
                Tag = tag,
                VersionMajor = bMaj,
                VersionMinor = bMin,
                MetaCount = metaCount,
                MetaOffset = metaOffset,
                DataOffset = dataOffset,
                DataSize = dataSize,
                Metadata = metas,
            });
        }

        return new GrubContainer(data, verMaj, verMin, headerSize, totalSize, blobs);
    }

    public IEnumerable<GrubBlob> GetBlobs(string tag) =>
        Blobs.Where(b => string.Equals(b.Tag, tag, StringComparison.Ordinal));

    private static string ReadReversedTag(ReadOnlySpan<byte> raw)
    {
        Span<byte> rev = [raw[3], raw[2], raw[1], raw[0]];
        return Encoding.ASCII.GetString(rev);
    }
}
