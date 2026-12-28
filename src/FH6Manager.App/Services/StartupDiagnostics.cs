using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FH6Manager.Core.Cars;

namespace FH6Manager.App.Services;

/// <summary>
/// 轻量级启动阶段耗时诊断日志 + 30 秒 UI 线程卡死看门狗：
/// - 写入软件根目录 logs/startup.log（256 KB 自动轮转到 .1，只读目录静默忽略，绝不写 C 盘）；
/// - 严禁记录用户本地绝对路径、用户名或完整账号 ID，仅记录阶段耗时、渲染模式、OS Build 与统计计数；
/// - 每步写入立即落盘，即使进程被硬卡死或强杀，最后一行也能精确指向卡死阶段。
/// </summary>
public static class StartupDiagnostics
{
    public const long MaxLogBytes = 256L * 1024;
    private static readonly object FileGate = new();
    private static readonly object WatchdogGate = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private static long _sessionStartTs;
    private static volatile string _lastPhase = "Init";
    private static volatile string? _sessionLogPath;
    private static CancellationTokenSource? _watchdogCts;
    private static Thread? _watchdogThread;

    public static string DefaultLogPath =>
        Path.Combine(CarCatalog.ResolveAppRoot(), "logs", "startup.log");

    public static string LastPhase => _lastPhase;

    public static bool BeginSession(bool softwareRendering, string? logPath = null)
    {
        _sessionStartTs = Stopwatch.GetTimestamp();
        _lastPhase = "App.OnStartup";
        _sessionLogPath = string.IsNullOrWhiteSpace(logPath) ? DefaultLogPath : logPath;

        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
            ?? "unknown";

        var tier = RenderCapability.Tier >> 16;
        var renderMode = RenderOptions.ProcessRenderMode;
        var header =
            $"=== Startup Session {DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz} ===" + Environment.NewLine +
            $"Version={version} OS={Environment.OSVersion.Version} Arch={RuntimeInformation.ProcessArchitecture} " +
            $"CPU={Environment.ProcessorCount} RenderMode={renderMode} SoftwareRequested={softwareRendering} Tier={tier}";

        return TryWriteLine(header, _sessionLogPath);
    }

    public static bool Mark(string phase, string? detail = null, string? logPath = null)
    {
        _lastPhase = phase;
        var startTs = _sessionStartTs;
        var elapsedMs = startTs == 0 ? 0L : (long)Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
        var line = string.IsNullOrWhiteSpace(detail)
            ? $"[+{elapsedMs,6}ms] {phase}"
            : $"[+{elapsedMs,6}ms] {phase} | {detail}";
        return TryWriteLine(line, logPath ?? _sessionLogPath);
    }

    public static bool TryWriteLine(string message, string? logPath = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(logPath) ? DefaultLogPath : logPath;
            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrWhiteSpace(dir)) return false;

            lock (FileGate)
            {
                Directory.CreateDirectory(dir);
                RotateIfNeeded(path);
                File.AppendAllText(path, message + Environment.NewLine, Utf8NoBom);
            }

            return true;
        }
        catch (Exception)
        {
            // 只读目录 / 磁盘满 / 权限受限时静默忽略
            return false;
        }
    }

    /// <summary>
    /// 启动期轻量 UI 线程卡死看门狗：默认仅在前 30 秒内每秒发送一次 Send 优先级心跳，
    /// 连续无响应 >= 3 秒即落盘 [UI-STALL]，避免常驻后台开销。
    /// </summary>
    public static void StartUiStallWatchdog(
        Dispatcher dispatcher,
        TimeSpan? activeDuration = null,
        TimeSpan? stallThreshold = null,
        TimeSpan? pollInterval = null,
        string? logPath = null)
    {
        if (dispatcher is null) return;

        var duration = activeDuration ?? TimeSpan.FromSeconds(30);
        var threshold = stallThreshold ?? TimeSpan.FromSeconds(3);
        var interval = pollInterval ?? TimeSpan.FromSeconds(1);
        var targetPath = logPath ?? _sessionLogPath ?? DefaultLogPath;

        StopWatchdog();

        lock (WatchdogGate)
        {
            var cts = new CancellationTokenSource();
            var thread = new Thread(() => RunWatchdog(dispatcher, duration, threshold, interval, targetPath, cts.Token))
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = "FH6-UiStallWatchdog",
            };
            _watchdogCts = cts;
            _watchdogThread = thread;
            thread.Start();
        }
    }

    public static void StopWatchdog()
    {
        CancellationTokenSource? cts;
        Thread? thread;
        lock (WatchdogGate)
        {
            cts = _watchdogCts;
            thread = _watchdogThread;
            _watchdogCts = null;
            _watchdogThread = null;
        }

        try { cts?.Cancel(); } catch { /* 忽略 */ }
        if (thread is not null && thread.IsAlive && !ReferenceEquals(thread, Thread.CurrentThread))
        {
            try { thread.Join(300); } catch { /* 忽略 */ }
        }

        try { cts?.Dispose(); } catch { /* 忽略 */ }
    }

    private static void RunWatchdog(
        Dispatcher dispatcher,
        TimeSpan duration,
        TimeSpan threshold,
        TimeSpan interval,
        string logPath,
        CancellationToken ct)
    {
        var watchStart = Stopwatch.GetTimestamp();
        try
        {
            while (!ct.IsCancellationRequested && Stopwatch.GetElapsedTime(watchStart) < duration)
            {
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    break;

                var pingStart = Stopwatch.GetTimestamp();
                // 使用无 Dispose 生命周期的 TaskCompletionSource，确保看门狗超时/停止后延迟执行的 UI 回调绝不抛出 ObjectDisposedException。
                var responded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    dispatcher.BeginInvoke(DispatcherPriority.Send, () => responded.TrySetResult(true));
                }
                catch (Exception)
                {
                    break;
                }

                if (!WaitForSignal(responded.Task, threshold, ct))
                {
                    var blockedMs = (long)Stopwatch.GetElapsedTime(pingStart).TotalMilliseconds;
                    var (wsMb, threadCount) = SampleProcessHealth();
                    TryWriteLine(
                        $"[UI-STALL] blocked>={blockedMs}ms phase={_lastPhase} ws={wsMb:0.0}MB threads={threadCount}",
                        logPath);

                    // 继续等待恢复或总监测窗口结束，以便记录总阻塞时长。
                    var remaining = duration - Stopwatch.GetElapsedTime(watchStart);
                    if (remaining > TimeSpan.Zero && WaitForSignal(responded.Task, remaining, ct))
                    {
                        var totalMs = (long)Stopwatch.GetElapsedTime(pingStart).TotalMilliseconds;
                        TryWriteLine(
                            $"[UI-STALL-RECOVERED] totalMs={totalMs} phase={_lastPhase}",
                            logPath);
                    }
                    else
                    {
                        break;
                    }
                }

                if (ct.WaitHandle.WaitOne(interval))
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception)
        {
            // 看门狗本身绝不抛出未处理异常
        }
    }

    private static bool WaitForSignal(Task task, TimeSpan timeout, CancellationToken ct)
    {
        var ms = (int)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 1, int.MaxValue);
        return task.Wait(ms, ct);
    }

    private static (double WorkingSetMb, int ThreadCount) SampleProcessHealth()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            return (proc.WorkingSet64 / 1024.0 / 1024.0, proc.Threads.Count);
        }
        catch (Exception)
        {
            return (0, 0);
        }
    }

    private static void RotateIfNeeded(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < MaxLogBytes) return;

        var backup = path + ".1";
        File.Move(path, backup, overwrite: true);
    }
}
