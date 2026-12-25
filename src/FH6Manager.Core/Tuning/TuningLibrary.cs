using System.Globalization;
using System.Text.RegularExpressions;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Tuning;

/// <summary>玩家调校库：只收录 Tuning_四位数车号_时间戳。</summary>
public static partial class TuningLibrary
{
    [GeneratedRegex(@"^Tuning_(\d{4})_(\d{14})$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    public static bool TryParseName(string containerName, out int containerCarId, out DateTimeOffset createdAt)
    {
        containerCarId = 0;
        createdAt = default;

        var m = NamePattern().Match(containerName);
        if (!m.Success) return false;

        containerCarId = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        return DateTimeOffset.TryParseExact(m.Groups[2].Value, "yyyyMMddHHmmss",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out createdAt);
    }

    private const long MaxTuningDataBytes = 2L * 1024 * 1024;
    private const long MaxHeaderFileBytes = 1L * 1024 * 1024;

    public static IReadOnlyList<TuningItem> Scan(SaveLocation location, CarCatalog catalog)
    {
        var items = new List<TuningItem>();
        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot))
        {
            try
            {
                var name = Path.GetFileName(dir);
                if (!TryParseName(name, out _, out _)) continue;
                if (TryRead(dir, catalog, out var item, out _)) items.Add(item);
            }
            catch (Exception)
            {
                // 单个容器被云同步锁住或 I/O 异常不中断整库扫描
            }
        }

        return items.OrderByDescending(i => i.SortTime).ToList();
    }

    public static bool TryRead(string dir, CarCatalog catalog, out TuningItem item, out string? error)
    {
        item = null!;
        error = null;

        var name = Path.GetFileName(dir);
        if (!TryParseName(name, out var containerCarId, out var downloadedAt))
        {
            error = "container name does not match Tuning_<4 digits>_<timestamp>";
            return false;
        }

        var dataPath = Path.Combine(dir, TuningCodec.PayloadFileName);
        if (!File.Exists(dataPath))
        {
            error = "Data not found";
            return false;
        }

        var dataInfo = new FileInfo(dataPath);
        if (dataInfo.Length > MaxTuningDataBytes)
        {
            error = $"Tuning Data 体积超过上限 ({dataInfo.Length} bytes)";
            return false;
        }

        TuningDocument doc;
        try
        {
            doc = TuningCodec.Parse(File.ReadAllBytes(dataPath));
        }
        catch (Exception ex)
        {
            error = "parse: " + ex.Message;
            return false;
        }

        var carId = doc.CarOrdinal > 0 ? doc.CarOrdinal : containerCarId;

        SaveHeader? header = null;
        var headerPath = Path.Combine(dir, "header");
        if (File.Exists(headerPath))
        {
            try
            {
                var headerInfo = new FileInfo(headerPath);
                if (headerInfo.Length <= MaxHeaderFileBytes)
                    header = SaveHeader.Parse(File.ReadAllBytes(headerPath));
            }
            catch (Exception) { /* header 损坏不影响条目 */ }
        }

        var thumbnail = new[] { "Thumb.png", "thumb.png", "bigThumb.webp" }
            .Select(f => new FileInfo(Path.Combine(dir, f)))
            .FirstOrDefault(f => f.Exists);

        catalog.TryGet(carId, out var car);

        item = new TuningItem
        {
            ContainerName = name,
            DirectoryPath = dir,
            ContainerCarId = containerCarId,
            CarId = carId,
            DownloadedAt = downloadedAt,
            Title = header?.DisplayName,
            Description = header?.Description,
            Author = header?.Author,
            CreatedAt = header?.CreatedAt,
            ModifiedAt = File.GetLastWriteTimeUtc(dataPath),
            DataVersion = doc.Version,
            DataVariant = doc.Variant,
            PayloadBytes = doc.BodyBytes + TuningCodec.HeaderBytes,
            NegativeSlots = doc.NegativeOnes,
            NumericValues = doc.PlausibleFloats,
            ThumbnailPath = thumbnail?.FullName,
            CarName = car?.Name,
            CarModel = car?.Model,
        };

        return true;
    }
}
