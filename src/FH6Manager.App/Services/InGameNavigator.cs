using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using FH6Manager.Core.Livery;
using FH6Manager.Core.Save;

namespace FH6Manager.App.Services;

public enum NavigationOutcome
{
    Completed,
    AlreadyAtOrigin,
    GameNotFound,
    GameElevated,
    ActivationFailed,
    FocusLost,
    MouseMoved,
    CancelledByUser,
    LiveryNotInSave,
}

public sealed record NavigationProgress(int Sent, int Total, string PositionLabel);

/// <summary>
/// 游戏内「我的设计」一键定位：只读重扫存档目录计算目标格，再用带硬件扫描码的 SendInput 发送最短方向键序列。
/// 六道护栏：实时重扫、UIPI 提权检测、强制前台、停靠鼠标、逐键焦点/鼠标/取消中断、独立节奏缓冲。
/// </summary>
public static class InGameNavigator
{
    private const int MouseTolerancePx = 12;
    private const int ErrorAccessDenied = 5;

    public static async Task<NavigationOutcome> NavigateAsync(
        string containersRoot,
        string containerName,
        InGameNavigationTiming timing,
        IProgress<NavigationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var gamePid = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 护栏 1：发键前实时重扫容器目录，避免游戏内刚增删涂装导致旧位次失效。
            InGameLiveryLayout layout;
            try
            {
                layout = InGameLiveryLayout.ScanQuick(containersRoot, timing.Rows, timing.ServerLiveriesOffset);
            }
            catch (Exception)
            {
                return NavigationOutcome.LiveryNotInSave;
            }

            if (!layout.TryGetSlot(containerName, out var slot))
                return NavigationOutcome.LiveryNotInSave;

            var plan = InGameLiveryLayout.PlanFromOrigin(slot);

            if (!TryFindGameWindow(out var gameHwnd, out gamePid))
                return NavigationOutcome.GameNotFound;

            // 护栏 2：UIPI 提权检测。
            if (IsOtherProcessElevated(gamePid))
                return NavigationOutcome.GameElevated;

            // 护栏 3：强制切至游戏前台并等待切换稳定。
            if (!await ActivateGameWindowAsync(gameHwnd, timing.SwitchDelayMs, cancellationToken).ConfigureAwait(false))
                return NavigationOutcome.ActivationFailed;

            if (cancellationToken.IsCancellationRequested) return NavigationOutcome.CancelledByUser;
            if (Native.GetForegroundWindow() != gameHwnd) return NavigationOutcome.FocusLost;

            if (plan.TotalPresses == 0)
                return NavigationOutcome.AlreadyAtOrigin;

            // 护栏 4：发键前把鼠标停靠到游戏窗口左上安全边缘（Fail-Closed：停靠失败立即中止，不发任何方向键）。
            if (!TryEnsureCursorParked(
                    timing.ParkCursor,
                    () =>
                    {
                        var ok = TryParkCursor(gameHwnd, out var pt);
                        return (ok, pt);
                    },
                    out var mouseGuard,
                    out var parked))
                return NavigationOutcome.ActivationFailed;

            var total = plan.TotalPresses;
            var sent = 0;
            progress?.Report(new NavigationProgress(0, total, slot.PositionLabel));

            for (var stepIndex = 0; stepIndex < plan.Steps.Count; stepIndex++)
            {
                var step = plan.Steps[stepIndex];
                for (var i = 0; i < step.Count; i++)
                {
                    // 护栏 5：逐键检查取消、前台焦点与鼠标位置。
                    if (cancellationToken.IsCancellationRequested) return NavigationOutcome.CancelledByUser;
                    if (Native.GetForegroundWindow() != gameHwnd) return NavigationOutcome.FocusLost;
                    if (mouseGuard && !IsCursorAt(parked)) return NavigationOutcome.MouseMoved;

                    await PressArrowAsync(step.Direction, timing.KeyHoldMs, cancellationToken).ConfigureAwait(false);
                    sent++;
                    progress?.Report(new NavigationProgress(sent, total, slot.PositionLabel));

                    // 护栏 6：首尾环绕首步与水平→垂直转向的独立缓冲。
                    if (i == 0 && step.StartsWithWrap && timing.WrapDelayMs > 0)
                        await Task.Delay(timing.WrapDelayMs, cancellationToken).ConfigureAwait(false);

                    if (i < step.Count - 1 && timing.KeyIntervalMs > 0)
                        await Task.Delay(timing.KeyIntervalMs, cancellationToken).ConfigureAwait(false);
                }

                if (step.Direction != NavDirection.Down && stepIndex < plan.Steps.Count - 1 && timing.TurnDelayMs > 0)
                    await Task.Delay(timing.TurnDelayMs, cancellationToken).ConfigureAwait(false);
            }

            return NavigationOutcome.Completed;
        }
        catch (OperationCanceledException)
        {
            return NavigationOutcome.CancelledByUser;
        }
        catch (Win32Exception)
        {
            return !IsCurrentProcessElevated() && gamePid > 0 && IsOtherProcessElevated(gamePid)
                ? NavigationOutcome.GameElevated
                : NavigationOutcome.FocusLost;
        }
        catch (Exception)
        {
            return NavigationOutcome.ActivationFailed;
        }
    }

    private static async Task PressArrowAsync(NavDirection direction, int holdMs, CancellationToken token)
    {
        var scan = direction switch
        {
            NavDirection.Left => (ushort)0x4B,
            NavDirection.Right => (ushort)0x4D,
            _ => (ushort)0x50,
        };

        SendScanKey(scan, keyUp: false);
        try
        {
            if (holdMs > 0) await Task.Delay(holdMs, token).ConfigureAwait(false);
        }
        finally
        {
            try { SendScanKey(scan, keyUp: true); } catch { /* 防止吞掉取消或原始异常 */ }
        }
    }

    private static void SendScanKey(ushort scanCode, bool keyUp)
    {
        var flags = Native.KEYEVENTF_SCANCODE | Native.KEYEVENTF_EXTENDEDKEY;
        if (keyUp) flags |= Native.KEYEVENTF_KEYUP;

        var inputs = new[]
        {
            new Native.INPUT
            {
                type = Native.INPUT_KEYBOARD,
                U = new Native.INPUTUNION
                {
                    ki = new Native.KEYBDINPUT
                    {
                        wVk = 0,
                        wScan = scanCode,
                        dwFlags = flags,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero,
                    },
                },
            },
        };

        var sent = Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
        if (sent != inputs.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SendInput 未能发送方向键（可能被 UIPI 拦截）");
    }

    private static bool TryFindGameWindow(out IntPtr hwnd, out int pid)
    {
        hwnd = IntPtr.Zero;
        pid = 0;

        var pids = new HashSet<uint>();
        foreach (var process in Process.GetProcessesByName(SaveLocator.GameProcessName))
        {
            try { pids.Add((uint)process.Id); } finally { process.Dispose(); }
        }

        if (pids.Count == 0) return false;

        long bestArea = 0;
        var foundHwnd = IntPtr.Zero;
        var foundPid = 0;
        Native.EnumWindows((candidate, _) =>
        {
            if (!Native.IsWindowVisible(candidate)) return true;
            Native.GetWindowThreadProcessId(candidate, out var windowPid);
            if (!pids.Contains(windowPid)) return true;
            if (!Native.GetWindowRect(candidate, out var rect)) return true;

            var width = rect.Right - rect.Left;
            var height = rect.Bottom - rect.Top;
            if (width <= 0 || height <= 0) return true;

            var area = (long)width * height;
            if (area <= bestArea) return true;

            bestArea = area;
            foundHwnd = candidate;
            foundPid = (int)windowPid;
            return true;
        }, IntPtr.Zero);

        hwnd = foundHwnd;
        pid = foundPid;
        return hwnd != IntPtr.Zero;
    }

    private static async Task<bool> ActivateGameWindowAsync(IntPtr gameHwnd, int switchDelayMs, CancellationToken token)
    {
        if (Native.GetForegroundWindow() != gameHwnd && !TryForceForeground(gameHwnd))
            return false;

        if (switchDelayMs > 0)
            await Task.Delay(switchDelayMs, token).ConfigureAwait(false);

        if (Native.GetForegroundWindow() != gameHwnd)
        {
            // 有一次重试，应对 Windows 前台锁的瞬时拒绝。
            TryForceForeground(gameHwnd);
            await Task.Delay(Math.Min(250, Math.Max(100, switchDelayMs)), token).ConfigureAwait(false);
        }

        return Native.GetForegroundWindow() == gameHwnd;
    }

    private static bool TryForceForeground(IntPtr gameHwnd)
    {
        if (Native.IsIconic(gameHwnd)) Native.ShowWindow(gameHwnd, Native.SW_RESTORE);
        else Native.ShowWindow(gameHwnd, Native.SW_SHOW);

        var currentThread = Native.GetCurrentThreadId();
        var foreground = Native.GetForegroundWindow();
        var foregroundThread = foreground != IntPtr.Zero ? Native.GetWindowThreadProcessId(foreground, out _) : 0;
        var targetThread = Native.GetWindowThreadProcessId(gameHwnd, out _);

        var attachedForeground = foregroundThread != 0 && foregroundThread != currentThread &&
                                 Native.AttachThreadInput(currentThread, foregroundThread, true);
        var attachedTarget = targetThread != 0 && targetThread != currentThread &&
                             targetThread != foregroundThread &&
                             Native.AttachThreadInput(currentThread, targetThread, true);

        try
        {
            Native.BringWindowToTop(gameHwnd);
            var ok = Native.SetForegroundWindow(gameHwnd);
            Native.SetActiveWindow(gameHwnd);
            return ok && Native.GetForegroundWindow() == gameHwnd;
        }
        finally
        {
            if (attachedTarget) Native.AttachThreadInput(currentThread, targetThread, false);
            if (attachedForeground) Native.AttachThreadInput(currentThread, foregroundThread, false);
        }
    }

    private static bool TryParkCursor(IntPtr gameHwnd, out Native.POINT parked)
    {
        parked = default;
        if (!Native.GetClientRect(gameHwnd, out var clientRect)) return false;

        var pt = new Native.POINT
        {
            X = Math.Min(16, Math.Max(0, (clientRect.Right - clientRect.Left) / 2)),
            Y = Math.Min(16, Math.Max(0, (clientRect.Bottom - clientRect.Top) / 2)),
        };
        if (!Native.ClientToScreen(gameHwnd, ref pt)) return false;
        if (!Native.SetCursorPos(pt.X, pt.Y)) return false;
        if (!Native.GetCursorPos(out parked))
            parked = pt;

        return true;
    }

    internal static bool IsCursorAt(Native.POINT parked) =>
        IsCursorAt(parked, static () =>
        {
            var ok = Native.GetCursorPos(out var pt);
            return (ok, pt);
        });

    internal static bool IsCursorAt(Native.POINT parked, Func<(bool Ok, Native.POINT Point)> getCursorPos)
    {
        var (ok, current) = getCursorPos();
        if (!ok) return false;
        var dx = (long)current.X - parked.X;
        var dy = (long)current.Y - parked.Y;
        return dx * dx + dy * dy <= (long)MouseTolerancePx * MouseTolerancePx;
    }

    internal static bool TryEnsureCursorParked(
        bool parkCursor,
        Func<(bool Ok, Native.POINT Point)> tryPark,
        out bool mouseGuard,
        out Native.POINT parked)
    {
        mouseGuard = false;
        parked = default;
        if (!parkCursor) return true;

        var (ok, pt) = tryPark();
        if (!ok) return false;

        parked = pt;
        mouseGuard = true;
        return true;
    }

    private static bool IsOtherProcessElevated(int pid)
    {
        if (IsCurrentProcessElevated()) return false;

        var process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process == IntPtr.Zero)
            return Marshal.GetLastWin32Error() == ErrorAccessDenied;

        try
        {
            if (!Native.OpenProcessToken(process, Native.TOKEN_QUERY, out var token))
                return Marshal.GetLastWin32Error() == ErrorAccessDenied;
            try
            {
                var size = Marshal.SizeOf<Native.TOKEN_ELEVATION>();
                var buffer = Marshal.AllocHGlobal(size);
                try
                {
                    return Native.GetTokenInformation(token, Native.TokenElevation, buffer, size, out _) &&
                           Marshal.ReadInt32(buffer) != 0;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                Native.CloseHandle(token);
            }
        }
        finally
        {
            Native.CloseHandle(process);
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static class Native
    {
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_SCANCODE = 0x0008;
        public const int SW_SHOW = 5;
        public const int SW_RESTORE = 9;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenElevation = 20;

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_ELEVATION
        {
            public uint TokenIsElevated;
        }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        public static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr SetActiveWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation,
            int tokenInformationLength, out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);
    }
}
