using System.IO;
using System.Security.Cryptography;
using SkiaSharp;

namespace FH6Manager.App.Services;

/// <summary>
/// 缩略图磁盘缓存：放在程序目录下的 cache/thumbs。
/// 键 = 源文件内容的 SHA-256；值 = 解码后的整图 PNG（与请求尺寸无关，命中后再缩放）。
/// 程序目录不可写时自动禁用，不写其它位置。
/// </summary>
public static class ThumbnailCache
{
    public const long MaxBytes = 256L * 1024 * 1024;
    private const long PruneToBytes = 200L * 1024 * 1024;

    private static readonly object Gate = new();
    private static volatile bool _initialized;
    private static bool _enabled;

    public static string Root { get; } = Path.Combine(AppContext.BaseDirectory, "cache", "thumbs");

    public static bool Enabled
    {
        get
        {
            EnsureInitialized();
            return _enabled;
        }
    }

    public static string Key(ReadOnlySpan<byte> source, int maxWidth) =>
        Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant()[..32] + "_" + maxWidth;

    public static SKImage? TryOpen(string key)
    {
        if (!Enabled) return null;

        try
        {
            var path = PathFor(key);
            if (!File.Exists(path)) return null;

            var data = File.ReadAllBytes(path);
            var image = SKImage.FromEncodedData(data);
            if (image is null) return null;

            try { File.SetLastAccessTimeUtc(path, DateTime.UtcNow); } catch { /* 忽略 */ }
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void Store(string key, SKBitmap bitmap)
    {
        if (!Enabled) return;

        try
        {
            var path = PathFor(key);
            if (File.Exists(path)) return;

            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 85);
            if (data is null) return;

            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..6];
            using (var stream = File.Create(temp)) data.SaveTo(stream);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception)
        {
            // 缓存失败不影响显示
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
            foreach (var file in Directory.GetFiles(Root, "*.png")) File.Delete(file);
        }
        catch (Exception)
        {
            // 忽略
        }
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
                PruneIfNeeded();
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

    private static void PruneIfNeeded()
    {
        try
        {
            var dir = new DirectoryInfo(Root);
            var files = dir.GetFiles("*.png");
            var total = files.Sum(f => f.Length);
            if (total <= MaxBytes) return;

            foreach (var file in files.OrderBy(f => f.LastAccessTimeUtc))
            {
                file.Delete();
                total -= file.Length;
                if (total <= PruneToBytes) break;
            }
        }
        catch (Exception)
        {
            // 忽略
        }
    }
}
