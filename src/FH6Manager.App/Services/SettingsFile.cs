using System.IO;
using System.Text;
using System.Text.Json;
using FH6Manager.App.Hud;

namespace FH6Manager.App.Services;

/// <summary>
/// settings.json 的读写：写同目录临时文件并刷盘后替换正式文件；
/// 损坏文件会保留为 .corrupt-* 备份，失败原因通过 LastError 返回。
/// </summary>
public sealed class SettingsFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly object _writeGate = new();

    public SettingsFile(string path) => Path = path;

    public string Path { get; }

    public string? LastError { get; private set; }

    public AppSettings Load()
    {
        LastError = null;

        if (!File.Exists(Path)) return new AppSettings();

        try
        {
            var json = File.ReadAllText(Path);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        }
        catch (JsonException ex)
        {
            var backup = PreserveCorruptFile();
            LastError = $"设置文件解析失败：{ex.Message}" +
                        (backup is null ? string.Empty : $"；损坏文件已备份到 {backup}");
            return new AppSettings();
        }
        catch (Exception ex)
        {
            LastError = $"读取设置失败（{Path}）：{ex.Message}";
            return new AppSettings();
        }
    }

    public bool Save(AppSettings settings)
    {
        lock (_writeGate)
        {
            string? temp = null;

            try
            {
                var directory = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                var json = JsonSerializer.Serialize(settings, Options);
                temp = Path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];

                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var bytes = Encoding.UTF8.GetBytes(json);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(Path))
                {
                    // 原子替换，并保留上一版为 .bak
                    File.Replace(temp, Path, Path + ".bak", ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temp, Path);
                }

                temp = null;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = $"保存设置失败（{Path}）：{ex.Message}";
                return false;
            }
            finally
            {
                if (temp is not null)
                {
                    try { File.Delete(temp); } catch { /* 残留临时文件不影响下次保存 */ }
                }
            }
        }
    }

    private string? PreserveCorruptFile()
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            var backup = Path + ".corrupt-" + stamp;
            var index = 1;
            while (File.Exists(backup))
                backup = Path + ".corrupt-" + stamp + "-" + index++;

            File.Move(Path, backup);
            return backup;
        }
        catch
        {
            return null;
        }
    }
}
