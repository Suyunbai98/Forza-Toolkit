using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using FH6Manager.Core.Cars;

namespace FH6Manager.Render.Discovery;

public sealed record CarAssetEntry(int CarOrdinal, string Slug, string ZipPath);

/// <summary>
/// CarOrdinal ↔ 游戏车模 ZIP 映射索引。
/// 优先使用 CarCatalog 中的 model 字段瞬时命中；缺失时可扫描车包内 &lt;slug&gt;.carbin 偏移 0x14 的 uint32 CarOrdinal，
/// 并支持落盘到 cache/render/car-index.json（按目录文件数+最新写入时间指纹失效）。
/// </summary>
public sealed class CarAssetIndex
{
    private readonly Dictionary<int, CarAssetEntry> _byOrdinal = new();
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

    /// <summary>扫描所有车包的 .carbin 偏移 0x14 提取权威 CarOrdinal（可从缓存加载或重建）。</summary>
    public int BuildOrLoadCache(string? cacheFilePath = null)
    {
        var fingerprint = ComputeDirectoryFingerprint();
        if (!string.IsNullOrWhiteSpace(cacheFilePath) && TryLoadCache(cacheFilePath, fingerprint))
            return _byOrdinal.Count;

        foreach (var (slug, zipPath) in _zipBySlug)
        {
            var ordinal = TryReadCarOrdinalFromZip(zipPath, slug);
            if (ordinal is > 0 and < 100_000)
                _byOrdinal[ordinal.Value] = new CarAssetEntry(ordinal.Value, slug, zipPath);
        }

        if (!string.IsNullOrWhiteSpace(cacheFilePath))
            TrySaveCache(cacheFilePath, fingerprint);

        return _byOrdinal.Count;
    }

    public static int? TryReadCarOrdinalFromZip(string zipPath, string? expectedSlug = null)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zipPath);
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
        catch (Exception)
        {
            return null;
        }
    }

    private string ComputeDirectoryFingerprint()
    {
        long maxTicks = 0;
        foreach (var zip in _zipBySlug.Values)
        {
            try
            {
                var ticks = File.GetLastWriteTimeUtc(zip).Ticks;
                if (ticks > maxTicks) maxTicks = ticks;
            }
            catch { /* 忽略 */ }
        }

        return $"{_zipBySlug.Count}:{maxTicks}";
    }

    private sealed class CacheModel
    {
        public string Fingerprint { get; set; } = string.Empty;
        public Dictionary<string, string> Ordinals { get; set; } = new();
    }

    private bool TryLoadCache(string cachePath, string expectedFingerprint)
    {
        try
        {
            if (!File.Exists(cachePath)) return false;
            var model = JsonSerializer.Deserialize<CacheModel>(File.ReadAllText(cachePath));
            if (model is null || model.Fingerprint != expectedFingerprint) return false;

            foreach (var (k, slug) in model.Ordinals)
            {
                if (int.TryParse(k, out var ord) && _zipBySlug.TryGetValue(slug, out var zipPath))
                    _byOrdinal[ord] = new CarAssetEntry(ord, slug, zipPath);
            }

            return _byOrdinal.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private void TrySaveCache(string cachePath, string fingerprint)
    {
        try
        {
            var dir = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var model = new CacheModel
            {
                Fingerprint = fingerprint,
                Ordinals = _byOrdinal.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value.Slug),
            };
            var json = JsonSerializer.Serialize(model, new JsonSerializerOptions { WriteIndented = false });
            var tmp = cachePath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, cachePath, overwrite: true);
        }
        catch
        {
            // 只读目录或磁盘满时静默忽略
        }
    }
}
