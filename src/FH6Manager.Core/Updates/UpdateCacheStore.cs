using System.Text;
using System.Text.Json;

namespace FH6Manager.Core.Updates;

/// <summary>
/// 更新检查缓存读写（默认放在程序目录 cache/update-cache.json，与 settings.json 解耦，避免滑块防抖重复刷写大文本更新日志）。
/// 损坏或目录不可写时静默降级，绝不抛异常影响启动。
/// </summary>
public sealed class UpdateCacheStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly object _gate = new();

    public UpdateCacheStore(string? path = null)
    {
        Path = string.IsNullOrWhiteSpace(path)
            ? System.IO.Path.Combine(AppContext.BaseDirectory, "cache", "update-cache.json")
            : path;
    }

    public string Path { get; }

    public UpdateCacheState Load()
    {
        lock (_gate)
        {
            if (!File.Exists(Path)) return new UpdateCacheState();

            try
            {
                var json = File.ReadAllText(Path, Utf8NoBom);
                return JsonSerializer.Deserialize(json, ReleaseJsonContext.Default.UpdateCacheState)
                       ?? new UpdateCacheState();
            }
            catch (Exception)
            {
                return new UpdateCacheState();
            }
        }
    }

    public void Save(UpdateCacheState state)
    {
        lock (_gate)
        {
            string? temp = null;
            try
            {
                var dir = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(state, ReleaseJsonContext.Default.UpdateCacheState);
                temp = Path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];

                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = Utf8NoBom.GetBytes(json);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(Path))
                    File.Replace(temp, Path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                else
                    File.Move(temp, Path);

                temp = null;
            }
            catch (Exception)
            {
                // 只读目录或磁盘满时静默忽略
            }
            finally
            {
                if (temp is not null)
                {
                    try { File.Delete(temp); } catch { /* 忽略 */ }
                }
            }
        }
    }
}
