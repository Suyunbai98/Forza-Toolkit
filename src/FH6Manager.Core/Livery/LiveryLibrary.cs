using System.Globalization;
using System.Text.RegularExpressions;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Livery;

/// <summary>
/// 玩家涂装库：只收录 <c>Livery_四位数编号_时间戳</c>。
/// 明确排除 BaseLivery（车漆基础层）、SoulBoundLivery（账号绑定涂装）。
/// </summary>
public static partial class LiveryLibrary
{
    [GeneratedRegex(@"^Livery_(\d{4})_(\d{14})$", RegexOptions.CultureInvariant)]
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

    private const long MaxPayloadFileBytes = 65L * 1024 * 1024;
    private const long MaxHeaderFileBytes = 1L * 1024 * 1024;

    public static IReadOnlyList<LiveryItem> Scan(
        SaveLocation location,
        CarCatalog catalog,
        bool computeHash = false,
        bool parseSections = false)
    {
        var items = new List<LiveryItem>();
        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot))
        {
            try
            {
                var name = Path.GetFileName(dir);
                if (!TryParseName(name, out _, out _)) continue;
                if (TryRead(dir, catalog, out var item, out _, parseSections)) items.Add(item);
            }
            catch (Exception)
            {
                // 单个容器被云同步锁住或 I/O 异常不中断整库扫描
            }
        }

        return items.OrderByDescending(i => i.SortTime).ToList();
    }

    public static bool TryRead(
        string dir,
        CarCatalog catalog,
        out LiveryItem item,
        out string? error,
        bool parseSections = false)
    {
        item = null!;
        error = null;

        var name = Path.GetFileName(dir);
        if (!TryParseName(name, out var containerCarId, out var downloadedAt))
        {
            error = "container name does not match Livery_<4 digits>_<timestamp>";
            return false;
        }

        var payloadPath = Path.Combine(dir, LiveryCodec.PayloadFileName);
        if (!File.Exists(payloadPath))
        {
            error = "C_livery not found";
            return false;
        }

        var payloadInfo = new FileInfo(payloadPath);
        if (payloadInfo.Length > MaxPayloadFileBytes)
        {
            error = $"C_livery 体积超过上限 ({payloadInfo.Length} bytes)";
            return false;
        }

        LiveryHeader liveryHeader;
        int sectionCount;
        LiveryEnvelope envelope;
        try
        {
            var bytes = File.ReadAllBytes(payloadPath);
            if (!LiveryCodec.TryDecodeEnvelope(bytes, out var env, out var decodeError) || env is null)
            {
                error = "envelope: " + decodeError;
                return false;
            }

            envelope = env;
            if (parseSections)
            {
                var doc = LiveryCodec.Parse(env.Payload);
                liveryHeader = doc.Header;
                sectionCount = doc.Tags.Count;
            }
            else
            {
                liveryHeader = LiveryCodec.ParseHeader(env.Payload);
                sectionCount = 0;
            }
        }
        catch (Exception ex)
        {
            error = "parse: " + ex.Message;
            return false;
        }

        // 车号以文件内为准
        var carId = liveryHeader.CarOrdinal ?? containerCarId;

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
            catch (Exception)
            {
                // header 读取异常不影响条目
            }
        }

        var thumbnail = new[] { "bigThumb.webp", "Thumb.png" }
            .Select(f => new FileInfo(Path.Combine(dir, f)))
            .FirstOrDefault(f => f.Exists);

        catalog.TryGet(carId, out var car);

        item = new LiveryItem
        {
            ContainerName = name,
            DirectoryPath = dir,
            ContainerCarId = containerCarId,
            CarId = carId,
            DownloadedAt = downloadedAt,
            LayerCount = LiveryLayers.TryCount(envelope.Payload),
            Title = header?.DisplayName,
            Description = header?.Description,
            Author = header?.Author,
            CreatedAt = header?.CreatedAt,
            ModifiedAt = File.GetLastWriteTimeUtc(payloadPath),
            PayloadVersion = (int)liveryHeader.Version,
            SectionCount = sectionCount,
            PayloadBytes = envelope.UncompressedLength,
            ThumbnailPath = thumbnail?.FullName,
            ThumbnailFileName = thumbnail?.Name,
            LiveryTokens = header is not null
                ? ThumbnailCacheManifest.ExtractLiveryTokens(header.Raw, header.ParsedBytes, carId)
                : [],
            CarName = car?.Name,
            CarModel = car?.Model,
        };

        return true;
    }
}
