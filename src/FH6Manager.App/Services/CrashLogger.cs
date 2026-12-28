using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using FH6Manager.Core.Cars;

namespace FH6Manager.App.Services;

/// <summary>
/// 全局未捕获异常日志：写入软件目录内的 logs\crash.log（绝不写 C 盘用户目录）。
/// 单文件超过 2 MB 自动轮转到 crash.log.1；目录不可写时静默忽略，绝不抛出二次异常。
/// </summary>
public static class CrashLogger
{
    public const long MaxLogBytes = 2L * 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string DefaultLogPath =>
        Path.Combine(CarCatalog.ResolveAppRoot(), "logs", "crash.log");

    public static bool TryLog(string source, Exception? exception, string? logPath = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(logPath) ? DefaultLogPath : logPath;
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(dir)) return false;

            var entry = FormatEntry(source, exception);

            lock (Gate)
            {
                Directory.CreateDirectory(dir);
                RotateIfNeeded(path);
                File.AppendAllText(path, entry, Utf8NoBom);
            }

            return true;
        }
        catch (Exception)
        {
            // 目录只读/无权限/磁盘满时静默忽略，严禁抛出二次异常
            return false;
        }
    }

    private static void RotateIfNeeded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < MaxLogBytes) return;

        var backup = path + ".1";
        File.Move(path, backup, overwrite: true);
    }

    private static string FormatEntry(string source, Exception? exception)
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
            ?? "unknown";

        var sb = new StringBuilder(1024);
        sb.AppendLine("====================================================================");
        sb.AppendLine($"Timestamp : {DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz}");
        sb.AppendLine($"Source    : {source}");
        sb.AppendLine($"Version   : {version}");
        sb.AppendLine($"OS        : {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription})");

        if (exception is not null)
        {
            sb.AppendLine($"Type      : {exception.GetType().FullName}");
            sb.AppendLine($"Message   : {exception.Message}");
            sb.AppendLine("StackTrace:");
            sb.AppendLine(exception.ToString());
        }
        else
        {
            sb.AppendLine("Type      : (null exception)");
        }

        sb.AppendLine();
        return sb.ToString();
    }
}
