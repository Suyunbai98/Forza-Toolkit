using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FH6Launcher;

/// <summary>
/// 无锁热更新替换器（零第三方依赖、零反射，兼容 PublishSingleFile + PublishTrimmed + InvariantGlobalization）。
/// </summary>
internal static class UpdateApplier
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    private const uint MB_ICONERROR = 0x00000010;
    private const string RollbackFailedMarker = "ROLLBACK_FAILED";
    private const string ApplyingMarker = "APPLYING";
    private const long MinUserCarTableBytes = 10L * 1024;

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private sealed class Options
    {
        public int Pid { get; set; }
        public long? PidStartUtcMs { get; set; }
        public string SourceDir { get; set; } = string.Empty;
        public string TargetDir { get; set; } = string.Empty;
        public string BackupDir { get; set; } = string.Empty;
        public string LaunchRelativePath { get; set; } = "启动 FH6 工具箱.exe";
        public string Version { get; set; } = string.Empty;
        public bool NoUi { get; set; }
    }

    private enum OpKind { MovedToBackup, CreatedFile, CreatedDir }

    private readonly record struct AppliedOp(OpKind Kind, string TargetPath, string? BackupPath);

    public static int Run(string[] args)
    {
        var opts = ParseArgs(args);
        if (string.IsNullOrWhiteSpace(opts.SourceDir) ||
            string.IsNullOrWhiteSpace(opts.TargetDir) ||
            string.IsNullOrWhiteSpace(opts.BackupDir))
        {
            ShowError(opts, "更新参数不完整（缺少 --source / --target / --backup）。");
            return 10;
        }

        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(opts.SourceDir));
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(opts.TargetDir));
        var backup = Path.TrimEndingDirectorySeparator(Path.GetFullPath(opts.BackupDir));
        var logPath = Path.Combine(target, "logs", "update.log");

        if (!Directory.Exists(source))
        {
            Log(logPath, $"[ERROR] Source directory not found: {source}");
            ShowError(opts, $"未找到已解压的更新目录：\n{source}");
            return 11;
        }

        if (!ValidateDirectoryLayout(source, target, backup, out var layoutError))
        {
            Log(logPath, $"[ERROR] Invalid update directory layout: {layoutError}");
            ShowError(opts, $"更新目录参数非法：{layoutError}");
            return 14;
        }

        var mutexName = BuildMutexName(target);
        using var mutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        if (!createdNew)
        {
            Log(logPath, "[WARN] Another updater instance is already running.");
            return 12;
        }

        // 检查是否存在未解决的回滚失败或上次中断的事务标记，严禁清空救援备份
        var rollbackFailedMarkerPath = Path.Combine(target, ".update", RollbackFailedMarker);
        var applyingMarkerPath = Path.Combine(target, ".update", ApplyingMarker);
        if (File.Exists(rollbackFailedMarkerPath) ||
            (File.Exists(applyingMarkerPath) && Directory.Exists(backup) && Directory.EnumerateFileSystemEntries(backup).Any()))
        {
            Log(logPath, "[ERROR] Unresolved previous update rollback/applying marker detected; aborting to preserve backup.");
            ShowError(opts,
                $"检测到上次更新存在未清理的异常恢复标记，为防止覆盖救援备份已中止本次更新。\n\n" +
                $"旧版本备份位置：\n{backup}\n\n请确认程序状态正常后手动处理 .update 目录再重试。");
            return 23;
        }

        Log(logPath, $"=== Update Apply Started | TargetVersion={opts.Version} | PID={opts.Pid} ===");

        // 1. 等待主程序进程彻底退出（防 PID 复用）
        if (!WaitForProcessExit(opts.Pid, opts.PidStartUtcMs, TimeSpan.FromSeconds(15), logPath))
        {
            ShowError(opts, "主程序未在 15 秒内退出，已取消替换（未改动任何文件）。\n请手动关闭程序后重试。");
            return 13;
        }

        // 预收集 source 相对路径（跳过软链接）并在修改 target 之前校验关键入口完整性
        var sourceFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(source, "*", SafeEnumOptions))
        {
            var rel = NormalizeRelPath(Path.GetRelativePath(source, file));
            if (IsProtectedPath(rel)) continue;
            sourceFiles[rel] = file;
        }

        if (!sourceFiles.ContainsKey("程序/FH6Manager.exe"))
        {
            Log(logPath, $"[ERROR] Source directory missing required entry '程序/FH6Manager.exe': {source}");
            ShowError(opts, $"更新暂存目录不完整（缺少 程序/FH6Manager.exe），已中止替换（未改动任何文件）。");
            return 15;
        }

        // 2. 执行备份 + 替换（任一步失败立即逆序回滚）
        var ops = new List<AppliedOp>(256);
        try
        {
            Directory.CreateDirectory(target);
            if (Directory.Exists(backup))
            {
                try { Directory.Delete(backup, recursive: true); } catch { /* 覆盖 */ }
            }
            Directory.CreateDirectory(backup);

            // 写入持久化事务标记：若中途断电/崩溃，下次绝不覆盖救援备份
            WriteApplyingMarker(applyingMarkerPath, opts.Version, logPath);

            // 2a. 探测即将覆盖的关键文件是否已解锁（应对杀软/资源管理器瞬时占用）
            foreach (var key in new[] { "启动 FH6 工具箱.exe", "程序/FH6Manager.exe", "程序/FH6Manager.dll" })
            {
                if (!sourceFiles.ContainsKey(key)) continue;
                var targetFile = Path.Combine(target, key.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(targetFile))
                    WaitForFileUnlock(targetFile, TimeSpan.FromSeconds(5), logPath);
            }

            // 2b. 将被覆盖的旧文件移入 backup
            foreach (var (rel, srcFile) in sourceFiles)
            {
                var dstFile = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(dstFile)) continue;

                if (ShouldPreserveUserCarTable(rel, srcFile, dstFile))
                {
                    Log(logPath, $"[SKIP] Preserving newer user car table: {rel}");
                    continue;
                }

                var bakFile = Path.Combine(backup, rel.Replace('/', Path.DirectorySeparatorChar));
                MoveFileWithRetry(dstFile, bakFile, logPath);
                ops.Add(new AppliedOp(OpKind.MovedToBackup, dstFile, bakFile));
            }

            // 2c. 清理托管目录（程序/、文档/）中已不存在于新包的非白名单孤儿旧文件
            foreach (var managed in new[] { "程序", "文档" })
            {
                var managedDir = Path.Combine(target, managed);
                if (!Directory.Exists(managedDir)) continue;

                foreach (var existing in Directory.EnumerateFiles(managedDir, "*", SafeEnumOptions).ToList())
                {
                    var rel = NormalizeRelPath(Path.GetRelativePath(target, existing));
                    if (IsProtectedPath(rel)) continue;
                    if (sourceFiles.ContainsKey(rel)) continue;

                    var bakFile = Path.Combine(backup, rel.Replace('/', Path.DirectorySeparatorChar));
                    MoveFileWithRetry(existing, bakFile, logPath);
                    ops.Add(new AppliedOp(OpKind.MovedToBackup, existing, bakFile));
                    Log(logPath, $"[PRUNE] Moved obsolete file to backup: {rel}");
                }
            }

            // 2d. 从 source 复制新文件到 target（先登记再写，确保半截文件一定被回滚删除）
            foreach (var (rel, srcFile) in sourceFiles)
            {
                var dstFile = Path.Combine(target, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(dstFile) && ShouldPreserveUserCarTable(rel, srcFile, dstFile))
                    continue;

                var dstDir = Path.GetDirectoryName(dstFile);
                if (!string.IsNullOrEmpty(dstDir))
                    EnsureDirectoryTracked(dstDir, target, ops);

                ops.Add(new AppliedOp(OpKind.CreatedFile, dstFile, null));
                CopyFileWithRetry(srcFile, dstFile, logPath);
            }

            DeleteApplyingMarker(applyingMarkerPath, logPath);
            Log(logPath, $"[OK] Replaced {sourceFiles.Count} files cleanly.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log(logPath, $"[ERROR] Update apply failed: {ex.GetType().Name}: {ex.Message}");
            var rollbackOk = Rollback(ops, logPath);
            if (!rollbackOk)
            {
                MarkRollbackFailed(target, logPath);
                ShowError(opts,
                    $"更新写入失败，且自动回滚未能完整恢复：{ex.Message}\n\n" +
                    $"旧版本备份已保留在：\n{backup}\n\n详细日志：{logPath}");
                return 21;
            }

            DeleteApplyingMarker(applyingMarkerPath, logPath);
            ShowError(opts,
                $"更新写入失败，已自动回滚到旧版本：{ex.Message}\n\n详细日志：{logPath}");
            return 20;
        }
        catch (Exception ex)
        {
            Log(logPath, $"[ERROR] Unexpected update error: {ex.GetType().Name}: {ex.Message}");
            var rollbackOk = Rollback(ops, logPath);
            if (!rollbackOk)
                MarkRollbackFailed(target, logPath);
            else
                DeleteApplyingMarker(applyingMarkerPath, logPath);

            ShowError(opts, $"更新失败{(rollbackOk ? "（已自动回滚）" : "（回滚未完成，请勿删除 .update\\backup）")}：{ex.Message}");
            return 22;
        }

        // 3. 拉起新版主程序
        if (!string.IsNullOrWhiteSpace(opts.LaunchRelativePath))
        {
            var targetWithSep = target + Path.DirectorySeparatorChar;
            var launchPath = Path.GetFullPath(Path.Combine(target, opts.LaunchRelativePath));
            if (launchPath.StartsWith(targetWithSep, StringComparison.OrdinalIgnoreCase) && File.Exists(launchPath))
            {
                try
                {
                    var psi = new ProcessStartInfo(launchPath)
                    {
                        WorkingDirectory = Path.GetDirectoryName(launchPath)!,
                        UseShellExecute = false,
                    };
                    if (!string.IsNullOrWhiteSpace(opts.Version))
                    {
                        psi.ArgumentList.Add("--updated-to");
                        psi.ArgumentList.Add(opts.Version);
                    }
                    using var _ = Process.Start(psi);
                    Log(logPath, $"[OK] Launched updated app: {launchPath}");
                }
                catch (Exception ex)
                {
                    Log(logPath, $"[WARN] Failed to relaunch updated app: {ex.Message}");
                    ShowError(opts, $"更新已完成，但自动重启失败，请手动启动：\n{launchPath}\n\n原因：{ex.Message}");
                    return 30;
                }
            }
        }

        return 0;
    }

    internal static bool IsProtectedPath(string normalizedRelPath)
    {
        var p = normalizedRelPath.TrimStart('/');
        if (string.IsNullOrEmpty(p)) return true;

        // 根目录保护目录
        if (StartsWithSegment(p, "备份") ||
            StartsWithSegment(p, "logs") ||
            StartsWithSegment(p, ".update"))
            return true;

        // 发行包双层目录：程序/ 下运行态配置与缩略图缓存
        if (StartsWithSegment(p, "程序/cache") ||
            IsProtectedSettingsFile(p, "程序/"))
            return true;

        // 兼容单层目录测试场景
        if (StartsWithSegment(p, "cache") ||
            StartsWithSegment(p, "thumbnails") ||
            IsProtectedSettingsFile(p, string.Empty))
            return true;

        return false;
    }

    private static bool IsProtectedSettingsFile(string normalizedRelPath, string prefix)
    {
        if (!normalizedRelPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var name = normalizedRelPath[prefix.Length..];
        if (name.IndexOf('/') >= 0) return false;

        return string.Equals(name, "settings.json", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "settings.json.bak", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("settings.json.corrupt-", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldPreserveUserCarTable(string normalizedRelPath, string sourceFile, string targetFile)
    {
        var isCars = string.Equals(normalizedRelPath, "数据/cars-gitee.json", StringComparison.OrdinalIgnoreCase);
        var isWheelSpecs = string.Equals(normalizedRelPath, "数据/car_wheel_specs.json", StringComparison.OrdinalIgnoreCase);
        if (!isCars && !isWheelSpecs)
            return false;

        try
        {
            var srcInfo = new FileInfo(sourceFile);
            var dstInfo = new FileInfo(targetFile);
            var minBytes = isCars ? MinUserCarTableBytes : 1L;
            return dstInfo.Exists &&
                   dstInfo.Length >= minBytes &&
                   dstInfo.LastWriteTimeUtc > srcInfo.LastWriteTimeUtc;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ValidateDirectoryLayout(string source, string target, string backup, out string error)
    {
        error = string.Empty;
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
        {
            error = "source 与 target 不得为同一目录";
            return false;
        }

        if (string.Equals(backup, target, StringComparison.OrdinalIgnoreCase))
        {
            error = "backup 与 target 不得为同一目录";
            return false;
        }

        if (string.Equals(source, backup, StringComparison.OrdinalIgnoreCase))
        {
            error = "source 与 backup 不得为同一目录";
            return false;
        }

        var sourcePrefix = source + Path.DirectorySeparatorChar;
        var backupPrefix = backup + Path.DirectorySeparatorChar;
        if (target.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "target 不得位于 source 目录内部";
            return false;
        }

        if (target.StartsWith(backupPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "target 不得位于 backup 目录内部";
            return false;
        }

        if (source.StartsWith(backupPrefix, StringComparison.OrdinalIgnoreCase) ||
            backup.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "source 与 backup 不得互为父子目录";
            return false;
        }

        return true;
    }

    private static void WriteApplyingMarker(string markerPath, string version, string logPath)
    {
        var dir = Path.GetDirectoryName(markerPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(
            markerPath,
            $"version={version}{Environment.NewLine}started={DateTimeOffset.Now:O}{Environment.NewLine}",
            Utf8NoBom);
        Log(logPath, $"[TX] Wrote APPLYING marker: {markerPath}");
    }

    private static void DeleteApplyingMarker(string markerPath, string logPath)
    {
        try
        {
            if (File.Exists(markerPath)) File.Delete(markerPath);
        }
        catch (Exception ex)
        {
            Log(logPath, $"[WARN] Failed to delete APPLYING marker: {ex.Message}");
        }
    }

    private static bool StartsWithSegment(string path, string segment) =>
        string.Equals(path, segment, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(segment + "/", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelPath(string rel) =>
        rel.Replace('\\', '/').TrimStart('/');

    private static bool WaitForProcessExit(int pid, long? expectedStartUtcMs, TimeSpan timeout, string logPath)
    {
        if (pid <= 0) return true;

        try
        {
            using var proc = Process.GetProcessById(pid);
            if (expectedStartUtcMs is { } expectedMs)
            {
                try
                {
                    var actualMs = new DateTimeOffset(proc.StartTime.ToUniversalTime()).ToUnixTimeMilliseconds();
                    if (Math.Abs(actualMs - expectedMs) > 2000)
                    {
                        Log(logPath, "[INFO] PID was reused by another process; proceeding.");
                        return true;
                    }
                }
                catch (Exception)
                {
                    // 读取 StartTime 受限时继续正常等待退出
                }
            }

            if (proc.WaitForExit((int)timeout.TotalMilliseconds))
                return true;

            Log(logPath, $"[ERROR] Process {pid} did not exit within {timeout.TotalSeconds:0}s.");
            return false;
        }
        catch (ArgumentException)
        {
            // 进程已退出
            return true;
        }
        catch (Exception ex)
        {
            Log(logPath, $"[ERROR] WaitForProcessExit error (fail-closed): {ex.Message}");
            return false;
        }
    }

    private static void WaitForFileUnlock(string path, TimeSpan timeout, string logPath)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(120);
            }
        }

        Log(logPath, $"[WARN] File still busy after {timeout.TotalSeconds:0}s: {path}");
    }

    private static void MoveFileWithRetry(string source, string destination, string logPath)
    {
        var dir = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(destination)) File.Delete(destination);
                File.Move(source, destination);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 6)
            {
                Log(logPath, $"[RETRY] Move attempt {attempt} failed for {source}: {ex.Message}");
                Thread.Sleep(attempt * 150);
            }
        }
    }

    private static void CopyFileWithRetry(string source, string destination, string logPath)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Copy(source, destination, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 4)
            {
                Log(logPath, $"[RETRY] Copy attempt {attempt} failed for {destination}: {ex.Message}");
                Thread.Sleep(attempt * 150);
            }
        }
    }

    private static void EnsureDirectoryTracked(string dir, string targetRoot, List<AppliedOp> ops)
    {
        var fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
        if (Directory.Exists(fullDir)) return;

        var missing = new Stack<string>();
        var current = fullDir;
        while (!string.IsNullOrEmpty(current) &&
               !Directory.Exists(current) &&
               !string.Equals(current, targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            missing.Push(current);
            current = Path.GetDirectoryName(current);
        }

        while (missing.Count > 0)
        {
            var create = missing.Pop();
            Directory.CreateDirectory(create);
            ops.Add(new AppliedOp(OpKind.CreatedDir, create, null));
        }
    }

    private static void DeleteFileWithRetry(string path, string logPath)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 5)
            {
                Log(logPath, $"[RETRY] Delete attempt {attempt} failed for {path}: {ex.Message}");
                Thread.Sleep(attempt * 150);
            }
        }
    }

    private static bool Rollback(List<AppliedOp> ops, string logPath)
    {
        var allOk = true;
        for (var i = ops.Count - 1; i >= 0; i--)
        {
            var op = ops[i];
            try
            {
                switch (op.Kind)
                {
                    case OpKind.CreatedFile:
                        if (File.Exists(op.TargetPath)) DeleteFileWithRetry(op.TargetPath, logPath);
                        break;

                    case OpKind.MovedToBackup:
                        if (op.BackupPath is not null && File.Exists(op.BackupPath))
                            MoveFileWithRetry(op.BackupPath, op.TargetPath, logPath);
                        break;

                    case OpKind.CreatedDir:
                        if (Directory.Exists(op.TargetPath) && !Directory.EnumerateFileSystemEntries(op.TargetPath).Any())
                            Directory.Delete(op.TargetPath, recursive: false);
                        break;
                }
            }
            catch (Exception ex)
            {
                allOk = false;
                Log(logPath, $"[ROLLBACK-ERROR] {op.Kind} {op.TargetPath}: {ex.Message}");
            }
        }

        Log(logPath, allOk ? "[ROLLBACK] Completed cleanly." : "[ROLLBACK] Finished with errors.");
        return allOk;
    }

    private static void MarkRollbackFailed(string targetRoot, string logPath)
    {
        try
        {
            var marker = Path.Combine(targetRoot, ".update", RollbackFailedMarker);
            var dir = Path.GetDirectoryName(marker);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(marker, DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture), Utf8NoBom);
        }
        catch (Exception ex)
        {
            Log(logPath, $"[WARN] Failed to write rollback marker: {ex.Message}");
        }
    }

    private static Options ParseArgs(string[] args)
    {
        var opts = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pid":
                    if (TryTake(args, ref i, out var pidText) && int.TryParse(pidText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
                        opts.Pid = pid;
                    break;
                case "--pid-start-utc":
                    if (TryTake(args, ref i, out var startText) && long.TryParse(startText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var startMs))
                        opts.PidStartUtcMs = startMs;
                    break;
                case "--source":
                    if (TryTake(args, ref i, out var src)) opts.SourceDir = src;
                    break;
                case "--target":
                    if (TryTake(args, ref i, out var dst)) opts.TargetDir = dst;
                    break;
                case "--backup":
                    if (TryTake(args, ref i, out var bak)) opts.BackupDir = bak;
                    break;
                case "--launch":
                    if (TryTake(args, ref i, out var launch)) opts.LaunchRelativePath = launch;
                    break;
                case "--version":
                    if (TryTake(args, ref i, out var ver)) opts.Version = ver;
                    break;
                case "--no-ui":
                    opts.NoUi = true;
                    break;
            }
        }

        return opts;
    }

    private static bool TryTake(string[] args, ref int i, out string value)
    {
        if (i + 1 < args.Length)
        {
            value = args[++i];
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static string BuildMutexName(string targetDir)
    {
        var normalized = targetDir.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
        return @"Local\FH6ToolboxUpdater_" + hash;
    }

    private static void Log(string logPath, string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(logPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            File.AppendAllText(logPath, line, Utf8NoBom);
        }
        catch (Exception)
        {
            // 日志失败绝不中断更新主流程
        }
    }

    private static void ShowError(Options opts, string message)
    {
        if (opts.NoUi) return;
        try { MessageBox(IntPtr.Zero, message, "FH6 工具箱 · 更新提示", MB_ICONERROR); }
        catch (Exception) { /* 忽略 */ }
    }
}
