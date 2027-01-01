using System.Collections.Concurrent;

namespace FH6Manager.Render.Models;

/// <summary>
/// 车模 .glb 磁盘缓存（位于 程序\cache\render\models\）：
/// 按源车包 ZIP 的 (Length, LastWriteTimeUtcTicks) 指纹失效，避免重复打开同一车型时反复解包。
/// 按规范化目标路径提供进程内单飞锁，防止并发切换同车型时重复解包与文件占用冲突。
/// </summary>
public sealed class CarModelCache
{
    public const long MaxCacheBytes = 1536L * 1024 * 1024; // 1.5 GB
    private const long PruneTargetBytes = 1200L * 1024 * 1024;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> BuildLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object PruneGate = new();
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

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
        var rootWithSep = Path.TrimEndingDirectorySeparator(CacheDirectory) + Path.DirectorySeparatorChar;
        if (!glbPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"非法缓存路径：{slug}");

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

            PruneIfExceedsLimit(glbPath);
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
        return $"v13|kit{bodyVariantIndex}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
    }

    private void PruneIfExceedsLimit(string protectedGlbPath)
    {
        lock (PruneGate)
        {
            try
            {
                if (!Directory.Exists(CacheDirectory)) return;
                var dir = new DirectoryInfo(CacheDirectory);
                var glbs = dir.GetFiles("*.glb");
                var total = glbs.Sum(f => f.Length);
                if (total <= MaxCacheBytes) return;

                foreach (var fi in glbs.OrderBy(f => f.LastWriteTimeUtc))
                {
                    if (string.Equals(fi.FullName, protectedGlbPath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        var len = fi.Length;
                        fi.Delete();
                        TryDeleteFile(fi.FullName + ".meta");
                        total -= len;
                        if (total <= PruneTargetBytes) break;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // 跳过正在被读取的 GLB
                    }
                }
            }
            catch (Exception)
            {
                // 缓存裁剪失败不影响主流程
            }
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? string.Empty).Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray())
            .Trim('.', ' ');
        if (string.IsNullOrEmpty(cleaned) || ReservedDeviceNames.Contains(cleaned))
            return "car_" + Math.Abs((name ?? string.Empty).GetHashCode(StringComparison.OrdinalIgnoreCase));
        return cleaned;
    }
}
