using System.IO;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图磁盘缓存：放在程序目录下的 cache/thumbs。
/// 键 = 标准化路径哈希 + 文件长度 + LastWriteTimeUtc.Ticks + maxWidth（只读 stat 信息，不再读整文件）。
/// 值 = 解码后的整图 PNG；热命中由 ThumbnailLoader 用 BitmapImage 一步加载。
/// 程序目录不可写时自动禁用，不写其它位置。
/// </summary>
public static class ThumbnailCache
{
    public const long MaxBytes = 256L * 1024 * 1024;
    private const long PruneToBytes = 200L * 1024 * 1024;
    private const long PruneCheckIntervalMs = 60_000;

    private static readonly object Gate = new();
    private static readonly object PruneGate = new();
    private static volatile bool _initialized;
    private static bool _enabled;
    private static long _lastPruneCheckTick;

    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "cache", "thumbs");

    public static bool Enabled
    {
        get
        {
            EnsureInitialized();
            return _enabled;
        }
    }

    public static string Key(string sourcePath, int maxWidth)
    {
        var normalized = Path.GetFullPath(sourcePath).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))
            .ToLowerInvariant()[..24];
        var info = new FileInfo(sourcePath);
        return $"{hash}_{info.Length}_{info.LastWriteTimeUtc.Ticks}_{maxWidth}";
    }

    /// <summary>快速无损 PNG 编码参数：用于单线程后台落盘，极大降低编码 CPU 开销。</summary>
    private static readonly SKPngEncoderOptions FastPngOptions = new(SKPngEncoderFilterFlags.None, zLibLevel: 1);

    /// <summary>热缓存快路径：仅 stat 检查缓存文件（完全只读，不修改访问时间以避免触发文件过滤驱动）。</summary>
    public static string? TryGetPath(string key)
    {
        if (!Enabled) return null;

        try
        {
            var path = PathFor(key);
            return File.Exists(path) ? path : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>将托管 BGRA 像素数组编码为快速 PNG 并原子写入磁盘缓存；成功返回路径，禁用或失败返回 null。</summary>
    public static unsafe string? StorePixels(string key, int width, int height, int stride, byte[] pixels)
    {
        if (!Enabled || width <= 0 || height <= 0 || stride < width * 4 || pixels.Length < stride * height)
            return null;

        var temp = "";
        try
        {
            var path = PathFor(key);
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            SKData? encoded;
            fixed (byte* ptr = pixels)
            {
                using var pixmap = new SKPixmap(info, (IntPtr)ptr, stride);
                using var wstream = new SKDynamicMemoryWStream();
                if (!pixmap.Encode(wstream, FastPngOptions)) return null;
                encoded = wstream.DetachAsData();
            }

            if (encoded is null) return null;
            using (encoded)
            {
                temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..6];
                using (var stream = File.Create(temp)) encoded.SaveTo(stream);
                File.Move(temp, path, overwrite: true);
            }

            CheckCacheCapacity();
            return path;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            try { if (temp.Length > 0 && File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
        }
    }

    /// <summary>将解码后的位图原子写入磁盘缓存；成功返回缓存文件路径，禁用或失败返回 null。</summary>
    public static string? Store(string key, SKBitmap bitmap)
    {
        if (!Enabled) return null;

        var temp = "";
        try
        {
            var path = PathFor(key);

            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 85);
            if (data is null) return null;

            // 不存在或损坏缓存重建时都允许覆盖；先写临时文件再原子替换。
            temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..6];
            using (var stream = File.Create(temp)) data.SaveTo(stream);
            File.Move(temp, path, overwrite: true);
            CheckCacheCapacity();
            return path;
        }
        catch (Exception)
        {
            // 缓存失败不影响显示
            return null;
        }
        finally
        {
            try { if (temp.Length > 0 && File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
        }
    }

    public static (int Files, long Bytes) GetStats()
    {
        try
        {
            if (!Directory.Exists(Root)) return (0, 0);
            var files = Directory.GetFiles(Root, "*.png");
            return (files.Length, files.Sum(f => new FileInfo(f).Length));
        }
        catch (Exception)
        {
            return (0, 0);
        }
    }

    public static void Clear()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var file in Directory.GetFiles(Root, "*.png"))
            {
                try { File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 单个被占用文件不中断整目录清理
                }
            }
        }
        catch (Exception)
        {
            // 忽略
        }
    }

    internal static void CheckCacheCapacity(bool force = false, long maxBytes = MaxBytes, long pruneToBytes = PruneToBytes)
    {
        if (!force)
        {
            var now = Environment.TickCount64;
            var last = Volatile.Read(ref _lastPruneCheckTick);
            if (last != 0 && now - last < PruneCheckIntervalMs)
                return;
            if (Interlocked.CompareExchange(ref _lastPruneCheckTick, now, last) != last)
                return;
        }
        else
        {
            Volatile.Write(ref _lastPruneCheckTick, Environment.TickCount64);
        }

        lock (PruneGate)
            PruneIfNeeded(maxBytes, pruneToBytes);
    }

    private static string PathFor(string key) => Path.Combine(Root, key + ".png");

    private static void EnsureInitialized()
    {
        if (_initialized) return;

        lock (Gate)
        {
            if (_initialized) return;

            try
            {
                Directory.CreateDirectory(Root);
                var probe = Path.Combine(Root, ".write-test");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                _enabled = true;
                CheckCacheCapacity(force: true);
            }
            catch (Exception)
            {
                _enabled = false;
            }

            // 必须在 _enabled 确定之后再发布初始化完成标记（volatile 写），
            // 否则并发线程可能看到 _initialized == true 但 _enabled 仍为 false。
            _initialized = true;
        }
    }

    private static void PruneIfNeeded(long maxBytes = MaxBytes, long pruneToBytes = PruneToBytes)
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            var dir = new DirectoryInfo(Root);
            var files = dir.GetFiles("*.png");
            var total = files.Sum(f => f.Length);
            if (total <= maxBytes) return;

            foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                try
                {
                    var len = file.Length;
                    file.Delete();
                    total -= len;
                    if (total <= pruneToBytes) break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 跳过当前被占用的缓存文件，继续清理其余旧文件
                }
            }
        }
        catch (Exception)
        {
            // 忽略
        }
    }
}
