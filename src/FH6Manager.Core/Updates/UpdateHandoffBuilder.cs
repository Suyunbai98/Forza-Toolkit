using System.Globalization;

namespace FH6Manager.Core.Updates;

/// <summary>
/// 更新交接准备器：
/// - 严格纯便携：所有临时文件与更新器均放在 &lt;appRoot&gt;\.update\，绝不回退 C 盘或申请 UAC；
/// - 严格校验外部跳转 URL 仅允许本仓库 GitHub / Gitee HTTPS 地址。
/// </summary>
public static class UpdateHandoffBuilder
{
    public const string LauncherFileName = "启动 FH6 工具箱.exe";
    public const string UpdaterFileName = "FH6Updater.exe";
    public const string UpdateFolderName = ".update";
    public const string RollbackFailedMarker = "ROLLBACK_FAILED";
    public const string ApplyingMarker = "APPLYING";
    public const string AppExeRelativePath = @"程序\FH6Manager.exe";

    public static string GetUpdateRoot(string appRoot) =>
        Path.Combine(Path.GetFullPath(appRoot), UpdateFolderName);

    public static string GetUpdaterDirectory(string appRoot) =>
        Path.Combine(GetUpdateRoot(appRoot), "updater");

    public static string GetBackupDirectory(string appRoot) =>
        Path.Combine(GetUpdateRoot(appRoot), "backup");

    public static bool IsAllowedExternalUrl(string? url, out Uri? safeUri)
    {
        safeUri = null;
        if (!TryValidateBaseHttpsUri(url, out var uri)) return false;

        if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            if (MatchesPathPrefix(uri.AbsolutePath, "/Suyunbai98/Forza-Toolkit"))
            {
                safeUri = uri;
                return true;
            }
            return false;
        }

        if (string.Equals(uri.Host, "gitee.com", StringComparison.OrdinalIgnoreCase))
        {
            if (MatchesPathPrefix(uri.AbsolutePath, "/suyunbai/Forza-Toolkit"))
            {
                safeUri = uri;
                return true;
            }
            return false;
        }

        return false;
    }

    public static bool IsAllowedDownloadUrl(string? url, out Uri? safeUri)
    {
        safeUri = null;
        if (!TryValidateBaseHttpsUri(url, out var uri)) return false;

        var host = uri.Host;
        if (string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            if (MatchesPathPrefix(uri.AbsolutePath, "/Suyunbai98/Forza-Toolkit"))
            {
                safeUri = uri;
                return true;
            }
            return false;
        }

        if (string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase))
        {
            if (MatchesPathPrefix(uri.AbsolutePath, "/repos/Suyunbai98/Forza-Toolkit"))
            {
                safeUri = uri;
                return true;
            }
            return false;
        }

        if (string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            safeUri = uri;
            return true;
        }

        if (string.Equals(host, "gitee.com", StringComparison.OrdinalIgnoreCase))
        {
            if (MatchesPathPrefix(uri.AbsolutePath, "/suyunbai/Forza-Toolkit"))
            {
                safeUri = uri;
                return true;
            }
            return false;
        }

        if (host.EndsWith(".gitee.com", StringComparison.OrdinalIgnoreCase))
        {
            safeUri = uri;
            return true;
        }

        return false;
    }

    private static bool TryValidateBaseHttpsUri(string? url, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(url)) return false;

        var raw = url.Trim();
        if (ContainsPathTraversal(raw)) return false;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrEmpty(parsed.UserInfo)) return false;
        if (!parsed.IsDefaultPort) return false;

        string decodedPath;
        try { decodedPath = Uri.UnescapeDataString(parsed.AbsolutePath); }
        catch { return false; }

        if (ContainsPathTraversal(parsed.AbsolutePath) || ContainsPathTraversal(decodedPath))
            return false;

        uri = parsed;
        return true;
    }

    private static bool ContainsPathTraversal(string value) =>
        value.Contains("..", StringComparison.Ordinal) ||
        value.Contains('\\', StringComparison.Ordinal) ||
        value.Contains("%2e", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("%5c", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesPathPrefix(string path, string prefix) =>
        string.Equals(path, prefix, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);

    public static bool IsPortableInstall(string appRoot)
    {
        if (string.IsNullOrWhiteSpace(appRoot)) return false;
        var root = Path.GetFullPath(appRoot);
        return File.Exists(Path.Combine(root, LauncherFileName)) &&
               File.Exists(Path.Combine(root, AppExeRelativePath));
    }

    /// <summary>探测软件根目录及程序子目录是否可写（不回退 C 盘、不弹 UAC）。</summary>
    public static bool CanWriteToDirectory(string appRoot)
    {
        if (string.IsNullOrWhiteSpace(appRoot)) return false;
        var root = Path.GetFullPath(appRoot);
        if (!TryProbeWrite(root)) return false;

        var programDir = Path.Combine(root, "程序");
        if (Directory.Exists(programDir) && !TryProbeWrite(programDir)) return false;

        return true;
    }

    private static bool TryProbeWrite(string dir)
    {
        string? probe = null;
        try
        {
            Directory.CreateDirectory(dir);
            probe = Path.Combine(dir, ".fh6-write-probe-" + Guid.NewGuid().ToString("N")[..8]);
            using (var fs = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fs.WriteByte(0);
            }

            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            if (probe is not null)
            {
                try { File.Delete(probe); } catch { /* 忽略 */ }
            }
            return false;
        }
    }

    public static UpdateHandoffPlan PrepareHandoff(
        string appRoot,
        string effectiveStagedDir,
        AppVersion newVersion,
        int currentPid,
        DateTimeOffset processStartUtc)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appRoot));
        var staged = Path.TrimEndingDirectorySeparator(Path.GetFullPath(effectiveStagedDir));
        var sourceLauncher = Path.Combine(root, LauncherFileName);
        if (!File.Exists(sourceLauncher))
            throw new FileNotFoundException($"未找到根目录启动器：{sourceLauncher}", sourceLauncher);

        if (!CanWriteToDirectory(root))
            throw new UnauthorizedAccessException($"软件目录无写入权限，无法执行自动更新：{root}");

        var updaterDir = GetUpdaterDirectory(root);
        if (Directory.Exists(updaterDir))
        {
            try { Directory.Delete(updaterDir, recursive: true); } catch { /* 覆盖写入 */ }
        }
        Directory.CreateDirectory(updaterDir);

        var updaterExe = Path.Combine(updaterDir, UpdaterFileName);
        File.Copy(sourceLauncher, updaterExe, overwrite: true);

        // 兼容非单文件开发态依赖（正式发行包为单文件裁剪 exe，不会命中）
        var launcherBaseName = Path.GetFileNameWithoutExtension(sourceLauncher);
        foreach (var ext in new[] { ".dll", ".runtimeconfig.json", ".deps.json" })
        {
            var dep = Path.Combine(root, launcherBaseName + ext);
            if (File.Exists(dep))
                File.Copy(dep, Path.Combine(updaterDir, Path.GetFileName(dep)), overwrite: true);
        }

        var backupDir = GetBackupDirectory(root);
        var args = new List<string>
        {
            "--apply-update",
            "--pid", currentPid.ToString(CultureInfo.InvariantCulture),
            "--pid-start-utc", processStartUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            "--source", staged,
            "--target", root,
            "--backup", backupDir,
            "--launch", LauncherFileName,
            "--version", newVersion.ToString(),
        };

        return new UpdateHandoffPlan(
            updaterExe,
            args,
            staged,
            root,
            backupDir,
            LauncherFileName,
            newVersion.ToString());
    }

    public static void CleanupUpdateArtifacts(string appRoot)
    {
        if (string.IsNullOrWhiteSpace(appRoot)) return;
        var updateRoot = GetUpdateRoot(appRoot);
        if (!Directory.Exists(updateRoot)) return;

        // 若上次更新回滚失败或替换事务意外中断，严禁删除 backup 救援目录
        if (File.Exists(Path.Combine(updateRoot, RollbackFailedMarker)) ||
            File.Exists(Path.Combine(updateRoot, ApplyingMarker)))
            return;

        try
        {
            Directory.Delete(updateRoot, recursive: true);
        }
        catch (Exception)
        {
            // 仍被短时占用时忽略，下次启动再清理
        }
    }
}
