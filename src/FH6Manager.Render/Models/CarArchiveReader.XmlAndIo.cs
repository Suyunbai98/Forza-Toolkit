using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using FH6Manager.Core.IO;
using FH6Manager.Core.Thumbnails;
using FH6Manager.Render.IO;

namespace FH6Manager.Render.Models;

public static partial class CarArchiveReader
{
    public static LiveryMasksDefinition? TryReadMasksXml(ZipArchive archive)
    {
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), "LiveryMasks/Masks.xml", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        try
        {
            using var stream = entry.Open();
            using var xr = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root is null) return null;

            var zones = new Dictionary<string, LiveryMaskZone>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in root.Elements())
            {
                var name = el.Name.LocalName;
                var valid = bool.TryParse(el.Attribute("valid")?.Value, out var v) && v;
                zones[name] = new LiveryMaskZone(
                    name,
                    valid,
                    AttrF(el, "xorigin"),
                    AttrF(el, "yorigin"),
                    AttrF(el, "top"),
                    AttrF(el, "bottom"),
                    AttrF(el, "left"),
                    AttrF(el, "right"),
                    el.Attribute("xAxis")?.Value ?? "+x",
                    el.Attribute("yAxis")?.Value ?? "+y",
                    AttrF(el, "xScale", 1f),
                    AttrF(el, "yScale", 1f),
                    AttrF(el, "rotation"));
            }

            return new LiveryMasksDefinition(zones);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static DecodedTexture? TryDecodeMaskTexture(string zipPath, string zoneName)
    {
        using var archive = SharedFileAccess.OpenZipRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), $"LiveryMasks/{zoneName}.swatchbin", StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        var bytes = ReadEntryBytes(entry);
        return BurGTexture.TryDecode(bytes, out var tex, out _) ? tex : null;
    }

    public static void EnsureSupportedCompression(ZipArchive archive)
    {
        foreach (var entry in archive.Entries)
        {
            if (entry.Length == 0) continue;
            // 验证压缩方法是否可被 .NET ZipArchive 读取（Store/Deflate）
            using var _ = entry.Open();
            break;
        }
    }

    public const long MaxCarAssetEntryBytes = 96L * 1024 * 1024;

    public static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        using var ms = new MemoryStream((int)Math.Clamp(entry.Length, 0, 64 * 1024 * 1024));
        BoundedStreamCopier.Copy(s, ms, MaxCarAssetEntryBytes, entry.FullName);
        return ms.ToArray();
    }


    private static float AttrF(XElement el, string attr, float fallback = 0f) =>
        float.TryParse(el.Attribute(attr)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f)
            ? f
            : fallback;
}
