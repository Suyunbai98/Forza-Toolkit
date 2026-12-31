using System.Collections.Concurrent;

namespace FH6Manager.Render.Models;

/// <summary>
/// 车模 .glb 磁盘缓存（位于 程序\cache\render\models\）：
/// 按源车包 ZIP 的 (Length, LastWriteTimeUtcTicks) 指纹失效，避免重复打开同一车型时反复解包。
/// 按规范化目标路径提供进程内单飞锁，防止并发切换同车型时重复解包与文件占用冲突。
/// </summary>
public sealed class CarModelCache
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> BuildLocks = new(StringComparer.OrdinalIgnoreCase);

    public string CacheDirectory { get; }

    public CarModelCache(string cacheDirectory)
    {
        CacheDirectory = Path.GetFullPath(cacheDirectory);
    }

    public string GetOrBuildGlb(string slug, string carZipPath, int bodyVariantIndex = 0, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(CacheDirectory);

        var safeSlug = SanitizeFileName(slug);
        var kit = Math.Max(0, bodyVariantIndex);
        var fileName = kit == 0 ? safeSlug + ".glb" : $"{safeSlug}_kit{kit}.glb";
        var glbPath = Path.GetFullPath(Path.Combine(CacheDirectory, fileName));
        var metaPath = glbPath + ".meta";
        var fingerprint = ComputeFingerprint(carZipPath, kit);

        if (IsCacheHit(glbPath, metaPath, fingerprint))
            return glbPath;

        var gate = BuildLocks.GetOrAdd(glbPath, static _ => new SemaphoreSlim(1, 1));
        gate.Wait(cancellationToken);
        try
        {
            // Double-Checked Locking：等待期间前一个线程可能已完成构建。
            if (IsCacheHit(glbPath, metaPath, fingerprint))
                return glbPath;

            cancellationToken.ThrowIfCancellationRequested();
            var scene = CarArchiveReader.LoadExterior(carZipPath, bodyVariantIndex: kit);
            cancellationToken.ThrowIfCancellationRequested();

            var token = Guid.NewGuid().ToString("N")[..8];
            var tempGlb = glbPath + ".tmp-" + token;
            var tempMeta = metaPath + ".tmp-" + token;
            try
            {
                MeshExporters.ExportGlb(scene, tempGlb, primaryUvChannel: 0, liveryUvChannel: 3);
                File.Move(tempGlb, glbPath, overwrite: true);
                File.WriteAllText(tempMeta, fingerprint);
                File.Move(tempMeta, metaPath, overwrite: true);
            }
            finally
            {
                TryDeleteFile(tempGlb);
                TryDeleteFile(tempMeta);
            }

            return glbPath;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool IsCacheHit(string glbPath, string metaPath, string fingerprint)
    {
        if (!File.Exists(glbPath) || !File.Exists(metaPath)) return false;
        try
        {
            return string.Equals(File.ReadAllText(metaPath).Trim(), fingerprint, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        if (!File.Exists(path)) return;
        try { File.Delete(path); } catch { /* 忽略 */ }
    }

    private static string ComputeFingerprint(string zipPath, int bodyVariantIndex)
    {
        var fi = new FileInfo(zipPath);
        return $"v10|kit{bodyVariantIndex}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
