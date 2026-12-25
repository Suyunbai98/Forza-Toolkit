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

    public static IReadOnlyList<LiveryItem> Scan(SaveLocation location, CarCatalog catalog, bool computeHash = false)
    {
        var items = new List<LiveryItem>();
        foreach (var dir in Directory.EnumerateDirectories(location.ContainersRoot))
        {
            var name = Path.GetFileName(dir);
            if (!TryParseName(name, out _, out _)) continue;
            if (TryRead(dir, catalog, out var item, out _)) items.Add(item);
        }

        return items.OrderByDescending(i => i.SortTime).ToList();
    }

    public static bool TryRead(string dir, CarCatalog catalog, out LiveryItem item, out string? error)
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

        LiveryDocument doc;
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
            doc = LiveryCodec.Parse(env.Payload);
        }
        catch (Exception ex)
        {
            error = "parse: " + ex.Message;
            return false;
        }

        // 车号以文件内为准
        var carId = doc.Header.CarOrdinal ?? containerCarId;

        SaveHeader? header = null;
        var headerPath = Path.Combine(dir, "header");
        if (File.Exists(headerPath)) header = SaveHeader.Parse(File.ReadAllBytes(headerPath));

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
            PayloadVersion = (int)doc.Header.Version,
            SectionCount = doc.Tags.Count,
            PayloadBytes = envelope.UncompressedLength,
            ThumbnailPath = thumbnail?.FullName,
            ThumbnailFileName = thumbnail?.Name,
            LiveryToken = header?.LiveryToken is { Length: > 0 } token ? token : null,
            CarName = car?.Name,
            CarModel = car?.Model,
        };

        return true;
    }
}
