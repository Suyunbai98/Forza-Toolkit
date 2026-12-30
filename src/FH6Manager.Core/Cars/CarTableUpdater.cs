using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FH6Manager.Core.IO;

namespace FH6Manager.Core.Cars;

public sealed record CarTableUpdateResult(bool Ok, int Entries, string? Source, string? Error, string? Path);

/// <summary>在线车型表更新：从 forzacardb.top 车辆索引页提取内置数据，校验后写入本地。</summary>
public static class CarTableUpdater
{
    public const string SourceUrl = "https://www.forzacardb.top/output/zh-hans.html";

    public static readonly string[] Sources = [SourceUrl];

    public const int MinimumFh6Entries = 600;

    /// <summary>单次在线车型表下载的响应体上限（20 MB）。</summary>
    public const long MaxResponseBytes = 20L * 1024 * 1024;

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = false,
    };

    // 复用 HttpClient，避免每次更新都新建连接池/Handler。
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("FH6Manager/1.0");
        return http;
    }

    public static async Task<CarTableUpdateResult> UpdateAsync(CancellationToken cancellationToken = default)
    {
        string? lastError = null;

        try
        {
            using var response = await Http.GetAsync(SourceUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (!string.Equals(response.RequestMessage?.RequestUri?.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return new CarTableUpdateResult(false, 0, SourceUrl,
                    "车型表请求被降级为非 HTTPS 连接，已拒绝更新", null);
            }

            var declaredLength = response.Content.Headers.ContentLength;
            if (declaredLength is > MaxResponseBytes)
            {
                return new CarTableUpdateResult(false, 0, SourceUrl,
                    $"车型表响应体过大（{declaredLength} > {MaxResponseBytes} 字节）", null);
            }

            var html = await ReadTextBoundedAsync(response, cancellationToken).ConfigureAwait(false);
            if (!TryExtractDataJson(html, out var dataJson, out var extractError))
            {
                return new CarTableUpdateResult(false, 0, SourceUrl, extractError, null);
            }

            if (!TryBuildTable(dataJson, out var table, out var buildError))
            {
                return new CarTableUpdateResult(false, 0, SourceUrl, buildError, null);
            }

            var json = JsonSerializer.Serialize(new { fh6 = table }, WriteOptions);
            if (!Validate(json, out var count, out var error))
            {
                return new CarTableUpdateResult(false, 0, SourceUrl, error, null);
            }

            // 统一写回软件自身 数据/ 目录（绝不写 C 盘 %LocalAppData%）。
            var dataDir = CarCatalog.ResolveWritableDataDirectory();
            var path = Path.Combine(dataDir, "cars-gitee.json");
            try
            {
                await WriteAtomicAsync(path, json, cancellationToken).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException)
            {
                return new CarTableUpdateResult(false, 0, SourceUrl,
                    "当前软件所在目录无写入权限，请将 FH6 工具箱移动到非系统保护目录（如 D 盘或桌面文件夹）后再更新车型表", null);
            }

            // 同步更新离线车轮/轮胎规格表（字段变更或解析异常不阻断主车型表更新成功）
            try
            {
                if (TryBuildWheelSpecJson(dataJson, out var wheelSpecJson, out _, out _))
                {
                    var wheelPath = Path.Combine(dataDir, CarWheelSpecCatalog.FileName);
                    await WriteAtomicAsync(wheelPath, wheelSpecJson, cancellationToken).ConfigureAwait(false);
                    CarWheelSpecCatalog.InvalidateCache();
                }
            }
            catch (Exception)
            {
                // 静默忽略附属表写入异常
            }

            return new CarTableUpdateResult(true, count, SourceUrl, null, path);
        }
        catch (Exception ex)
        {
            lastError = ex.Message;
        }

        return new CarTableUpdateResult(false, 0, SourceUrl, lastError ?? "在线数据获取失败", null);
    }

    /// <summary>按 20 MB 上限读取响应体并解码为 UTF-8；超限立即抛 InvalidDataException。</summary>
    private static async Task<string> ReadTextBoundedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await BoundedStreamCopier.CopyAsync(stream, buffer, MaxResponseBytes, "车型表响应", cancellationToken)
            .ConfigureAwait(false);
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>先写同目录 .tmp 文件，再原子替换正式文件；失败时清理临时文件。</summary>
    internal static async Task WriteAtomicAsync(string path, string json, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            await File.WriteAllTextAsync(temp, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略清理失败 */ }
            throw;
        }
    }

    /// <summary>从页面中提取 const DATA = {...} 的 JSON 对象。</summary>
    public static bool TryExtractDataJson(string html, out string json, out string? error)
    {
        json = string.Empty;
        error = null;

        var match = Regex.Match(html, @"\bconst\s+DATA\s*=\s*\{", RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            error = "页面中未找到车辆数据";
            return false;
        }

        var start = match.Index + match.Length - 1;

        var depth = 0;
        var inString = false;
        var escaped = false;

        for (var i = start; i < html.Length; i++)
        {
            var ch = html[i];

            if (inString)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
                continue;
            }

            if (ch == '"') { inString = true; continue; }
            if (ch == '{') depth++;
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    json = html.Substring(start, i - start + 1);
                    return true;
                }
            }
        }

        error = "车辆数据不完整";
        return false;
    }

    /// <summary>将 DATA.cols / DATA.rows 转为旧版 { fh6: { id: "年份 车名" } } 结构。</summary>
    public static bool TryBuildTable(string dataJson, out SortedDictionary<int, string> table, out string? error)
    {
        table = new SortedDictionary<int, string>();
        error = null;

        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("cols", out var cols) || !root.TryGetProperty("rows", out var rows) ||
                cols.ValueKind != JsonValueKind.Array || rows.ValueKind != JsonValueKind.Array)
            {
                error = "车辆数据结构不符";
                return false;
            }

            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var i = 0;
            foreach (var col in cols.EnumerateArray())
            {
                if (col.ValueKind == JsonValueKind.String && col.GetString() is { } name)
                    index[name] = i;
                i++;
            }

            if (!index.TryGetValue("id", out var idCol) ||
                !index.TryGetValue("year", out var yearCol) ||
                !index.TryGetValue("name_en", out var nameEnCol))
            {
                error = "车辆数据缺少 id/year/name_en 列";
                return false;
            }

            var nameCol = index.TryGetValue("name", out var n) ? n : -1;

            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() <= Math.Max(idCol, Math.Max(yearCol, nameEnCol)))
                    continue;

                if (!row[idCol].TryGetInt32(out var id) || id <= 0) continue;

                var year = row[yearCol].ValueKind == JsonValueKind.Number && row[yearCol].TryGetInt32(out var y) ? y : 0;
                var name = row[nameEnCol].ValueKind == JsonValueKind.String ? row[nameEnCol].GetString() : null;
                if (string.IsNullOrWhiteSpace(name) && nameCol >= 0 && nameCol < row.GetArrayLength() &&
                    row[nameCol].ValueKind == JsonValueKind.String)
                    name = row[nameCol].GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;

                table[id] = year > 0 ? $"{year} {name.Trim()}" : name.Trim();
            }

            if (table.Count < MinimumFh6Entries)
            {
                error = $"车辆条目过少（{table.Count} < {MinimumFh6Entries}）";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = "车辆数据解析失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 从 DATA.full / DATA.fullRows / DATA.tireW / DATA.wideFull 提取离线车轮与轮胎规格 JSON。
    /// </summary>
    public static bool TryBuildWheelSpecJson(string dataJson, out string wheelSpecJson, out int count, out string? error)
    {
        wheelSpecJson = string.Empty;
        count = 0;
        error = null;

        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("full", out var fullCols) || fullCols.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("fullRows", out var fullRows) || fullRows.ValueKind != JsonValueKind.Array)
            {
                error = "车辆数据缺少 full/fullRows 字段";
                return false;
            }

            var colIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var idx = 0;
            foreach (var col in fullCols.EnumerateArray())
            {
                if (col.ValueKind == JsonValueKind.Object &&
                    col.TryGetProperty("n", out var nameEl) &&
                    nameEl.ValueKind == JsonValueKind.String &&
                    nameEl.GetString() is { } name)
                {
                    colIndex[name] = idx;
                }
                idx++;
            }

            string[] requiredCols =
            [
                "Id", "MediaName",
                "FrontTireWidthMM", "FrontTireAspect", "FrontWheelDiameterIN",
                "RearTireWidthMM", "RearTireAspect", "RearWheelDiameterIN",
                "FrontStockRideHeight", "RearStockRideHeight", "IsOpenWheel"
            ];

            foreach (var colName in requiredCols)
            {
                if (!colIndex.ContainsKey(colName))
                {
                    error = $"车辆数据缺少必需列：{colName}";
                    return false;
                }
            }

            var cId = colIndex["Id"];
            var cMedia = colIndex["MediaName"];
            var cFw = colIndex["FrontTireWidthMM"];
            var cFa = colIndex["FrontTireAspect"];
            var cFd = colIndex["FrontWheelDiameterIN"];
            var cRw = colIndex["RearTireWidthMM"];
            var cRa = colIndex["RearTireAspect"];
            var cRd = colIndex["RearWheelDiameterIN"];
            var cFrh = colIndex["FrontStockRideHeight"];
            var cRrh = colIndex["RearStockRideHeight"];
            var cOw = colIndex["IsOpenWheel"];

            var hasTireW = root.TryGetProperty("tireW", out var tireWObj) && tireWObj.ValueKind == JsonValueKind.Object;
            var hasWideFull = root.TryGetProperty("wideFull", out var wideFullObj) && wideFullObj.ValueKind == JsonValueKind.Object;

            var entries = new SortedDictionary<int, (string Media, int Fw, int Fa, double Fd, int Rw, int Ra, double Rd, double Frh, double Rrh, bool Ow, int Sfw, int Srw, List<(double Ft, double Rt, int Kfw, int Krw)> Kits)>();

            foreach (var row in fullRows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Array) continue;
                var len = row.GetArrayLength();
                if (cId >= len || cMedia >= len || cFw >= len || cFa >= len || cFd >= len ||
                    cRw >= len || cRa >= len || cRd >= len || cFrh >= len || cRrh >= len || cOw >= len)
                    continue;

                var id = ReadRowInt(row[cId]);
                if (id <= 0) continue;

                var media = row[cMedia].ValueKind == JsonValueKind.String ? row[cMedia].GetString()?.Trim() ?? string.Empty : string.Empty;
                var fw = ReadRowInt(row[cFw]);
                var fa = ReadRowInt(row[cFa]);
                var fd = ReadRowDouble(row[cFd]);
                var rw = ReadRowInt(row[cRw]);
                var ra = ReadRowInt(row[cRa]);
                var rd = ReadRowDouble(row[cRd]);
                var frh = ReadRowDouble(row[cFrh]);
                var rrh = ReadRowDouble(row[cRrh]);
                var ow = ReadRowInt(row[cOw]) != 0;

                if (fw <= 0 || rw <= 0 || fd <= 0 || rd <= 0) continue;

                var idKey = id.ToString();
                var sfw = 0;
                var srw = 0;
                if (hasTireW && tireWObj.TryGetProperty(idKey, out var tw) && tw.ValueKind == JsonValueKind.Object)
                {
                    if (tw.TryGetProperty("sf", out var sfEl)) sfw = ReadRowInt(sfEl);
                    if (tw.TryGetProperty("sr", out var srEl)) srw = ReadRowInt(srEl);
                }

                var kits = new List<(double Ft, double Rt, int Kfw, int Krw)>();
                if (hasWideFull && wideFullObj.TryGetProperty(idKey, out var wf) && wf.ValueKind == JsonValueKind.Object)
                {
                    if (wf.TryGetProperty("s", out var sArr) && sArr.ValueKind == JsonValueKind.Array && sArr.GetArrayLength() >= 10)
                    {
                        if (sfw <= 0) sfw = ReadRowInt(sArr[8]);
                        if (srw <= 0) srw = ReadRowInt(sArr[9]);
                    }

                    if (wf.TryGetProperty("k", out var kArr) && kArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var kEl in kArr.EnumerateArray())
                        {
                            if (kEl.ValueKind != JsonValueKind.Array || kEl.GetArrayLength() < 13) continue;
                            kits.Add((
                                Ft: ReadRowDouble(kEl[7]),
                                Rt: ReadRowDouble(kEl[8]),
                                Kfw: ReadRowInt(kEl[11]),
                                Krw: ReadRowInt(kEl[12])));
                        }
                    }
                }

                entries[id] = (media, fw, fa, fd, rw, ra, rd, frh, rrh, ow, sfw, srw, kits);
            }

            if (entries.Count < MinimumFh6Entries)
            {
                error = $"车轮规格条目过少（{entries.Count} < {MinimumFh6Entries}）";
                return false;
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = false }))
            {
                writer.WriteStartObject();
                writer.WriteString("_source", SourceUrl);
                writer.WriteString("_updated", DateTime.UtcNow.ToString("yyyy-MM-dd"));
                writer.WriteStartObject("cars");

                foreach (var (id, item) in entries)
                {
                    writer.WriteStartObject(id.ToString());
                    writer.WriteString("media", item.Media);
                    writer.WriteNumber("fw", item.Fw);
                    writer.WriteNumber("fa", item.Fa);
                    writer.WriteNumber("fd", Math.Round(item.Fd, 2));
                    writer.WriteNumber("rw", item.Rw);
                    writer.WriteNumber("ra", item.Ra);
                    writer.WriteNumber("rd", Math.Round(item.Rd, 2));
                    writer.WriteNumber("frh", Math.Round(item.Frh, 4));
                    writer.WriteNumber("rrh", Math.Round(item.Rrh, 4));
                    writer.WriteBoolean("ow", item.Ow);
                    if (item.Sfw > 0) writer.WriteNumber("sfw", item.Sfw);
                    if (item.Srw > 0) writer.WriteNumber("srw", item.Srw);

                    if (item.Kits.Count > 0)
                    {
                        writer.WriteStartArray("kits");
                        foreach (var k in item.Kits)
                        {
                            writer.WriteStartObject();
                            writer.WriteNumber("ft", Math.Round(k.Ft, 4));
                            writer.WriteNumber("rt", Math.Round(k.Rt, 4));
                            writer.WriteNumber("fw", k.Kfw);
                            writer.WriteNumber("rw", k.Krw);
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                    }

                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            wheelSpecJson = Encoding.UTF8.GetString(ms.ToArray());
            count = entries.Count;
            return true;
        }
        catch (Exception ex)
        {
            error = "车轮规格数据解析失败：" + ex.Message;
            return false;
        }
    }

    private static int ReadRowInt(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var iv)) return iv;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dv)) return (int)Math.Round(dv);
        return 0;
    }

    private static double ReadRowDouble(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var dv)) return dv;
        return 0d;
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
