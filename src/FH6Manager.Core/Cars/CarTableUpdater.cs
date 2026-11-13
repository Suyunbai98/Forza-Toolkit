using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FH6Manager.Core.Cars;

public sealed record CarTableUpdateResult(bool Ok, int Entries, string? Source, string? Error, string? Path);

/// <summary>在线车型表更新：Gitee → GitHub → jsDelivr 依次尝试，校验后写入本地。</summary>
public static class CarTableUpdater
{
    public static readonly string[] Sources =
    [
        "https://gitee.com/hx_zh/fh6-livery-viewer/raw/main/cars.json",
        "https://raw.githubusercontent.com/Hx-zh/fh6-livery-viewer/main/cars.json",
        "https://fastly.jsdelivr.net/gh/hx-zh/fh6-livery-viewer@main/cars.json",
    ];

    public const int MinimumFh6Entries = 600;

    public static async Task<CarTableUpdateResult> UpdateAsync(CancellationToken cancellationToken = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FH6Manager/0.2");

        string? lastError = null;

        foreach (var source in Sources)
        {
            try
            {
                var json = await http.GetStringAsync(source, cancellationToken).ConfigureAwait(false);
                if (!Validate(json, out var count, out var error))
                {
                    lastError = error;
                    continue;
                }

                var path = Path.Combine(CarCatalog.ResolveDataDirectory(), "cars-gitee.json");
                await File.WriteAllTextAsync(path, json, new UTF8Encoding(false), cancellationToken)
                    .ConfigureAwait(false);

                return new CarTableUpdateResult(true, count, source, null, path);
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        return new CarTableUpdateResult(false, 0, null, lastError ?? "全部数据源均失败", null);
    }

    public static bool Validate(string json, out int count, out string? error)
    {
        count = 0;
        error = null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("fh6", out var fh6) ||
                fh6.ValueKind != JsonValueKind.Object)
            {
                error = "结构不符（缺少 fh6 表）";
                return false;
            }

            var valid = 0;
            foreach (var property in fh6.EnumerateObject())
            {
                if (!int.TryParse(property.Name, out _)) continue;
                if (property.Value.ValueKind != JsonValueKind.String) continue;
                if (string.IsNullOrWhiteSpace(property.Value.GetString())) continue;
                valid++;
            }

            if (valid < MinimumFh6Entries)
            {
                error = $"fh6 条目过少（{valid} < {MinimumFh6Entries}）";
                return false;
            }

            count = valid;
            return true;
        }
        catch (Exception ex)
        {
            error = "JSON 解析失败：" + ex.Message;
            return false;
        }
    }
}
