using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FH6Manager.Core.Livery;

public sealed record LiveryExportResult(string FilePath, long Bytes, string Sha256);

/// <summary>
/// 涂装导出包（.fh6livery，本质是 zip）：原样保留 C_livery 与 header 字节，
/// 导入时无需重新编码；meta.json 只作人类可读与校验用。
/// </summary>
public static class LiveryExport
{
    public const string Extension = ".fh6livery";
    public const string Schema = "fh6.livery/1";

    public static LiveryExportResult Export(LiveryItem item, string destinationFile)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationFile))!);

        var payloadPath = Path.Combine(item.DirectoryPath, "C_livery");
        var headerPath = Path.Combine(item.DirectoryPath, "header");

        var payload = File.ReadAllBytes(payloadPath);
        var header = File.Exists(headerPath) ? File.ReadAllBytes(headerPath) : [];

        var meta = new
        {
            schema = Schema,
            container = item.ContainerName,
            carId = item.CarId,
            containerCarId = item.ContainerCarId,
            carIdMismatch = item.CarIdMismatch,
            carName = item.CarName,
            carModel = item.CarModel,
            title = item.DisplayTitle,
            author = item.Author,
            description = item.Description,
            createdAt = item.CreatedAt?.ToString("O"),
            payloadVersion = item.PayloadVersion,
            sections = item.SectionCount,
            payloadBytes = item.PayloadBytes,
            payloadSha256 = SHA256.HashData(payload),
            headerSha256 = header.Length > 0 ? SHA256.HashData(header) : null,
            thumbnail = item.ThumbnailFileName,
            exportedAt = DateTimeOffset.Now.ToString("O"),
            tool = "FH6Manager/0.1",
        };

        using (var zip = ZipFile.Open(destinationFile, ZipArchiveMode.Create))
        {
            Write(zip, "meta.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(meta,
                new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
            Write(zip, "C_livery.bin", payload);
            if (header.Length > 0) Write(zip, "header.bin", header);

            if (item.ThumbnailPath is not null && File.Exists(item.ThumbnailPath))
            {
                var name = "preview" + Path.GetExtension(item.ThumbnailPath).ToLowerInvariant();
                Write(zip, name, File.ReadAllBytes(item.ThumbnailPath));
            }
        }

        var info = new FileInfo(destinationFile);
        using var stream = File.OpenRead(destinationFile);
        var sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        return new LiveryExportResult(Path.GetFullPath(destinationFile), info.Length, sha);
    }

    public static string SuggestFileName(LiveryItem item)
    {
        var car = Safe(item.CarName ?? $"car{item.CarId}");
        var title = Safe(item.DisplayTitle);
        return $"{car}__{title}{Extension}";
    }

    private static string Safe(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) sb.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        var result = sb.ToString().Trim();
        return result.Length > 60 ? result[..60] : result.Length == 0 ? "livery" : result;
    }

    private static void Write(ZipArchive zip, string name, byte[] content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(content);
    }
}
