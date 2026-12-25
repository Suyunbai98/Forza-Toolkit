using System.Globalization;
using System.Text.Json;

namespace FH6Manager.Core.Save;

/// <summary>FH6 存档定位（实测：Xbox PGS 容器 + Steam/MS Store 共用）。</summary>
public sealed record SaveLocation
{
    public required string ContainersRoot { get; init; }
    public required string PgsUserRoot { get; init; }
    public required string CurrentLink { get; init; }
    public required string VersionFolder { get; init; }
    public string? SaveVersion { get; init; }
    public string? Aumid { get; init; }
    public long? SyncStatus { get; init; }
    public long? UploadVersion { get; init; }
    public long? TotalQuotaBytes { get; init; }
    public long? TotalSizeBytes { get; init; }
    public bool GameRunning { get; init; }
    public GameTitle Game { get; init; } = GameTitle.Unknown;
}

public static class SaveLocator
{
    public const string GameProcessName = "forzahorizon6";

    public static IReadOnlyList<SaveLocation> DiscoverAll()
    {
        var roots = new List<string>();
        roots.AddRange(FromMetadataFiles());
        var env = Environment.GetEnvironmentVariable("FH6_SAVE_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) roots.Add(env);
        roots.AddRange(FromKnownPgsLocations());

        var result = new List<SaveLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var normalized = Normalize(root);
            if (normalized is null || !seen.Add(normalized)) continue;
            var loc = TryLoad(normalized);
            if (loc is not null) result.Add(loc);
        }

        return result;
    }

    public static SaveLocation? DiscoverDefault() => DiscoverAll().FirstOrDefault();

    private static IEnumerable<string> FromMetadataFiles()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var gameDir = Path.Combine(local, "ForzaHorizon6");
        if (!Directory.Exists(gameDir)) yield break;

        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(gameDir, "SaveFolderMetadata_*").ToList(); }
        catch (Exception) { yield break; }

        foreach (var dir in dirs)
        {
            string? text = null;
            try
            {
                var file = Path.Combine(dir, "LastSaveFolderLocation");
                if (!File.Exists(file)) continue;
                text = File.ReadAllText(file).Trim('\0', '\r', '\n', ' ');
            }
            catch (Exception) { /* 单条元数据异常跳过 */ }

            if (!string.IsNullOrEmpty(text)) yield return text;
        }
    }

    private static IEnumerable<string> FromKnownPgsLocations()
    {
        foreach (var root in FixedDriveRoots())
        {
            var pgs = Path.Combine(root, "XboxGames", "GameSave", "pgs");
            if (!Directory.Exists(pgs)) continue;

            IEnumerable<string> users;
            try { users = Directory.EnumerateDirectories(pgs).ToList(); }
            catch (Exception) { continue; }

            foreach (var user in users)
            {
                string? candidate = null;
                try
                {
                    var current = Path.Combine(user, "current");
                    if (Directory.Exists(current)) candidate = Path.Combine(current, "ContainersRoot");
                }
                catch (Exception) { /* 单个目录异常跳过 */ }

                if (candidate is not null) yield return candidate;
            }
        }
    }

    /// <summary>所有已就绪的固定磁盘根目录（不再硬编码 C/D/E/F，支持 G:、H: 等盘符）。</summary>
    internal static IEnumerable<string> FixedDriveRoots()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            string? root = null;
            try
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    root = drive.RootDirectory.FullName;
            }
            catch (Exception)
            {
                // 某些虚拟/异常驱动器访问属性会抛异常，跳过即可
            }

            if (root is not null) yield return root;
        }
    }

    private static string? Normalize(string raw)
    {
        try
        {
            var path = Path.TrimEndingDirectorySeparator(raw.Trim());
            if (path.Length == 0) return null;
            if (!path.EndsWith("ContainersRoot", StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(path, "ContainersRoot");
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return Directory.Exists(full) ? full : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static SaveLocation? TryLoad(string containersRoot)
    {
        try
        {
            var currentLink = Directory.GetParent(containersRoot)?.FullName ?? containersRoot;
            var pgsUserRoot = Directory.GetParent(currentLink)?.FullName ?? currentLink;

            var versionFolder = Path.GetFileName(currentLink);
            var resolved = ResolveLink(currentLink);
            if (resolved is not null)
                versionFolder = Path.GetFileName(resolved.TrimEnd(Path.DirectorySeparatorChar));

            var saveVersion = ReadSaveVersion(Path.Combine(containersRoot, "SaveVersion", "SaveVersion"));
            var context = ReadContext(pgsUserRoot);

            return new SaveLocation
            {
                ContainersRoot = containersRoot,
                PgsUserRoot = pgsUserRoot,
                CurrentLink = currentLink,
                VersionFolder = versionFolder,
                SaveVersion = saveVersion,
                Aumid = context?.Aumid,
                SyncStatus = context?.SyncStatus,
                UploadVersion = context?.UploadVersion,
                TotalQuotaBytes = context?.TotalQuota,
                TotalSizeBytes = context?.TotalSize,
                GameRunning = IsGameRunning(),
                Game = GameTitleExtensions.Detect(context?.Aumid, pgsUserRoot),
            };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ResolveLink(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string? ReadSaveVersion(string file)
    {
        if (!File.Exists(file)) return null;
        try
        {
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length < 4) return null;
            var len = Math.Min(BitConverter.ToUInt32(bytes, 0), (uint)(bytes.Length - 4));
            return System.Text.Encoding.ASCII.GetString(bytes, 4, (int)len).Trim('\0');
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed record ContextInfo(string? Aumid, long? SyncStatus, long? UploadVersion, long? TotalQuota, long? TotalSize);

    private static ContextInfo? ReadContext(string pgsUserRoot)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(pgsUserRoot, "*.json"))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith("extended", StringComparison.OrdinalIgnoreCase)) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                    if (!doc.RootElement.TryGetProperty("Context", out var ctx)) continue;
                    return new ContextInfo(
                        Str(ctx, "Aumid"),
                        Num(ctx, "SyncStatus"),
                        Num(ctx, "UploadVersion"),
                        Num(ctx, "TotalQuota"),
                        Num(ctx, "TotalSize"));
                }
                catch (Exception)
                {
                    // 单个 JSON 损坏不中断继续扫描其他上下文文件
                }
            }
        }
        catch (Exception)
        {
            // 上下文文件缺失/损坏不影响扫描
        }

        return null;
    }

    private static string? Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Num(JsonElement e, string prop)
    {
        if (!e.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l)) return l;
        if (v.ValueKind == JsonValueKind.String &&
            long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    public static bool IsGameRunning()
    {
        try
        {
            var processes = System.Diagnostics.Process.GetProcessesByName(GameProcessName);
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }
        catch (Exception)
        {
            return false;
        }
    }
}
