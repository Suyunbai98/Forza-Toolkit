using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using FH6Manager.Core.Cars;
using FH6Manager.Render.IO;

namespace FH6Manager.Render.Discovery;

public sealed record CarAssetEntry(int CarOrdinal, string Slug, string ZipPath);

/// <summary>
/// CarOrdinal ↔ 游戏车模 ZIP 映射索引。
/// 优先使用 CarCatalog 中的 model 字段瞬时命中；缺失时可扫描车包内 &lt;slug&gt;.carbin 偏移 0x14 的 uint32 CarOrdinal，
/// 并支持落盘到 cache/render/car-index.json（按目录文件数+最新写入时间指纹失效）。
/// </summary>
public sealed class CarAssetIndex
{
    private readonly ConcurrentDictionary<int, CarAssetEntry> _byOrdinal = new();
    private readonly Dictionary<string, string> _zipBySlug = new(StringComparer.OrdinalIgnoreCase);

    public string CarsDirectory { get; }
    public int ZipCount => _zipBySlug.Count;
    public int IndexedOrdinalCount => _byOrdinal.Count;

    public CarAssetIndex(string carsDirectory)
    {
        CarsDirectory = Path.GetFullPath(carsDirectory);
        if (Directory.Exists(CarsDirectory))
        {
            foreach (var zip in Directory.EnumerateFiles(CarsDirectory, "*.zip", SearchOption.TopDirectoryOnly))
            {
                var slug = Path.GetFileNameWithoutExtension(zip);
                if (!string.IsNullOrWhiteSpace(slug))
                    _zipBySlug[slug] = zip;
            }
        }
    }

    public bool TryResolveBySlug(string slug, out string zipPath) =>
        _zipBySlug.TryGetValue(slug.Trim(), out zipPath!);

    public bool TryResolveCarZip(int carOrdinal, CarCatalog? catalog, out CarAssetEntry? entry)
    {
        if (_byOrdinal.TryGetValue(carOrdinal, out var cached))
        {
            entry = cached;
            return true;
        }

        if (catalog is not null &&
            catalog.TryGet(carOrdinal, out var info) &&
            !string.IsNullOrWhiteSpace(info.Model) &&
            _zipBySlug.TryGetValue(info.Model, out var zipPath))
        {
            entry = new CarAssetEntry(carOrdinal, info.Model, zipPath);
            _byOrdinal[carOrdinal] = entry;
            return true;
        }

        entry = null;
        return false;
    }

    public static int? TryReadCarOrdinalFromZip(string zipPath, string? expectedSlug = null)
    {
        try
        {
            using var archive = SharedFileAccess.OpenZipRead(zipPath);
            ZipArchiveEntry? carbin = null;

            if (!string.IsNullOrWhiteSpace(expectedSlug))
                carbin = archive.GetEntry(expectedSlug + ".carbin");

            carbin ??= archive.Entries.FirstOrDefault(e =>
                !e.FullName.Contains('/') &&
                !e.FullName.Contains('\\') &&
                e.FullName.EndsWith(".carbin", StringComparison.OrdinalIgnoreCase));

            if (carbin is null) return null;

            using var stream = carbin.Open();
            Span<byte> header = stackalloc byte[0x18];
            var read = 0;
            while (read < header.Length)
            {
                var n = stream.Read(header[read..]);
                if (n <= 0) return null;
                read += n;
            }

            var ordinal = BinaryPrimitives.ReadUInt32LittleEndian(header[0x14..]);
            return ordinal is > 0 and < 100_000 ? (int)ordinal : null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[CarAssetIndex] TryReadCarOrdinalFromZip({zipPath}): {ex.Message}");
            return null;
        }
    }
}
