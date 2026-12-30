using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FH6Manager.Render.Discovery;

public sealed record GameInstallInfo(
    string InstallRoot,
    string MediaRoot,
    string CarsDirectory,
    string Source,
    int CarZipCount,
    bool IsReadable,
    string? ReadabilityNote);

/// <summary>
/// 只读探测本机 Forza Horizon 6 安装目录（Steam 注册表 + VDF / 固定盘浅层扫描 / 用户显式目录）。
/// 严格排除 FH4 / FH5 等非 6 代目录，并在打开 3D 预览前抽检车包可读性。
/// </summary>
public static partial class GameInstallLocator
{
    private static readonly string[] CandidateSubPaths =
    [
        @"SteamLibrary\steamapps\common\ForzaHorizon6",
        @"SteamLibrary\steamapps\common\Forza Horizon 6",
        @"Steam\steamapps\common\ForzaHorizon6",
        @"Steam\steamapps\common\Forza Horizon 6",
        @"Program Files (x86)\Steam\steamapps\common\ForzaHorizon6",
        @"Program Files (x86)\Steam\steamapps\common\Forza Horizon 6",
        @"XboxGames\Forza Horizon 6",
        @"XboxGames\ForzaHorizon6",
        @"Games\Forza Horizon 6",
    ];

    public static GameInstallInfo? Locate(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            var hit = InspectCandidate(explicitRoot, "explicit");
            if (hit is not null) return hit;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var steamLib in ReadSteamLibraryFolders())
            {
                foreach (var folder in new[] { "ForzaHorizon6", "Forza Horizon 6" })
                {
                    var candidate = Path.Combine(steamLib, "steamapps", "common", folder);
                    var hit = InspectCandidate(candidate, "steam");
                    if (hit is not null) return hit;
                }
            }
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
            foreach (var sub in CandidateSubPaths)
            {
                var candidate = Path.Combine(drive.RootDirectory.FullName, sub);
                var hit = InspectCandidate(candidate, "scan");
                if (hit is not null) return hit;
            }
        }

        return null;
    }

    /// <summary>校验路径并归一化 media\Cars；拒绝包含 FH4/FH5 等非 6 代标记的目录。</summary>
    public static GameInstallInfo? InspectCandidate(string? candidateRoot, string source)
    {
        if (string.IsNullOrWhiteSpace(candidateRoot)) return null;

        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidateRoot)); }
        catch { return null; }

        if (IsOtherForzaTitle(full)) return null;
        if (!Directory.Exists(full)) return null;

        // 归一化 Steam 版 (<root>\media\Cars) 与 MS Store/Xbox 版 (<root>\Content\media\Cars)
        var mediaCandidates = new[]
        {
            Path.Combine(full, "media"),
            Path.Combine(full, "Content", "media"),
            full,
        };

        foreach (var media in mediaCandidates)
        {
            if (IsOtherForzaTitle(media)) continue;
            var carsDir = Path.Combine(media, "Cars");
            if (!Directory.Exists(carsDir)) continue;

            string[] zips;
            try
            {
                zips = Directory.GetFiles(carsDir, "*.zip", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return new GameInstallInfo(full, media, carsDir, source, 0, false, $"无权枚举车模目录：{ex.Message}");
            }

            if (zips.Length == 0) continue;

            var (readable, note) = CheckZipReadable(zips[0]);
            return new GameInstallInfo(full, media, carsDir, source, zips.Length, readable, note);
        }

        return null;
    }

    public static bool IsOtherForzaTitle(string path)
    {
        var p = path.Replace('/', '\\');
        return OtherForzaRegex().IsMatch(p);
    }

    public static IReadOnlyList<string> ParseSteamLibraryFoldersVdf(string vdfContent)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in VdfPathRegex().Matches(vdfContent))
        {
            var raw = m.Groups[1].Value.Replace(@"\\", @"\").Trim();
            if (string.IsNullOrEmpty(raw)) continue;
            if (seen.Add(raw)) result.Add(raw);
        }

        return result;
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> ReadSteamLibraryFolders()
    {
        var libs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamPath = key?.GetValue("SteamPath") as string;
            if (string.IsNullOrWhiteSpace(steamPath)) return libs;

            steamPath = Path.GetFullPath(steamPath.Replace('/', Path.DirectorySeparatorChar));
            if (seen.Add(steamPath)) libs.Add(steamPath);

            var vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (var p in ParseSteamLibraryFoldersVdf(File.ReadAllText(vdf)))
                {
                    if (seen.Add(p)) libs.Add(p);
                }
            }
        }
        catch (Exception)
        {
            // 注册表受限或缺失时安静降级到磁盘浅层扫描
        }

        return libs;
    }

    private static (bool Readable, string? Note) CheckZipReadable(string sampleZip)
    {
        try
        {
            using var fs = new FileStream(sampleZip, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[4];
            var read = fs.Read(header);
            if (read < 4)
                return (false, "样本车包文件过短或为空");

            // 标准 ZIP 本地文件头魔数 PK\x03\x04
            if (header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04)
                return (true, null);

            return (false, $"样本车包头部异常（可能被商店加密保护）：{Path.GetFileName(sampleZip)}");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "无权读取车模文件（Microsoft Store / Xbox 加密目录受限）");
        }
        catch (Exception ex)
        {
            return (false, $"读取车模失败：{ex.Message}");
        }
    }

    [GeneratedRegex(@"Forza\s*Horizon\s*[1-5](?!\d)|\\FH[1-5]\\|\\FH[1-5]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherForzaRegex();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VdfPathRegex();
}
