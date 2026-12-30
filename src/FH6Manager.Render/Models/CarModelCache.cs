namespace FH6Manager.Render.Models;

/// <summary>
/// 车模 .glb 磁盘缓存（位于 程序\cache\render\models\）：
/// 按源车包 ZIP 的 (Length, LastWriteTimeUtcTicks) 指纹失效，避免重复打开同一车型时反复解包。
/// </summary>
public sealed class CarModelCache
{
    public string CacheDirectory { get; }

    public CarModelCache(string cacheDirectory)
    {
        CacheDirectory = Path.GetFullPath(cacheDirectory);
    }

    public string GetOrBuildGlb(string slug, string carZipPath, int bodyVariantIndex = 0)
    {
        Directory.CreateDirectory(CacheDirectory);

        var safeSlug = SanitizeFileName(slug);
        var kit = Math.Max(0, bodyVariantIndex);
        var fileName = kit == 0 ? safeSlug + ".glb" : $"{safeSlug}_kit{kit}.glb";
        var glbPath = Path.Combine(CacheDirectory, fileName);
        var metaPath = glbPath + ".meta";
        var fingerprint = ComputeFingerprint(carZipPath, kit);

        if (File.Exists(glbPath) && File.Exists(metaPath))
        {
            try
            {
                if (string.Equals(File.ReadAllText(metaPath).Trim(), fingerprint, StringComparison.Ordinal))
                    return glbPath;
            }
            catch { /* 重建 */ }
        }

        var scene = CarArchiveReader.LoadExterior(carZipPath, bodyVariantIndex: kit);
        var tempGlb = glbPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            MeshExporters.ExportGlb(scene, tempGlb, primaryUvChannel: 0, liveryUvChannel: 3);
            File.Move(tempGlb, glbPath, overwrite: true);
            File.WriteAllText(metaPath, fingerprint);
        }
        finally
        {
            if (File.Exists(tempGlb))
            {
                try { File.Delete(tempGlb); } catch { /* 忽略 */ }
            }
        }

        return glbPath;
    }

    private static string ComputeFingerprint(string zipPath, int bodyVariantIndex)
    {
        var fi = new FileInfo(zipPath);
        return $"v8|kit{bodyVariantIndex}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
