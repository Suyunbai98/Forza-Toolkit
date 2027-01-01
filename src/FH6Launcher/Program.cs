using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FH6Launcher;

/// <summary>
/// 发行包根目录的启动器：把参数原样转交给 程序\FH6Manager.exe。
/// 只负责定位与启动，不做任何业务逻辑；找不到程序时用系统对话框提示。
/// </summary>
internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    private const uint MB_ICONERROR = 0x00000010;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--apply-update", StringComparison.Ordinal))
            return UpdateApplier.Run(args[1..]);

        var baseDir = AppContext.BaseDirectory;
        var target = Path.Combine(baseDir, "程序", "FH6Manager.exe");

        if (!File.Exists(target))
        {
            MessageBox(IntPtr.Zero,
                $"未找到程序文件：\n{target}\n\n请保持压缩包解压后的目录结构完整（启动器与 程序/数据/文档 在同一目录）。",
                "FH6 工具箱", MB_ICONERROR);
            return 1;
        }

        try
        {
            var start = new ProcessStartInfo(target)
            {
                WorkingDirectory = Path.GetDirectoryName(target)!,
                UseShellExecute = false,
            };

            foreach (var arg in args)
                start.ArgumentList.Add(arg);

            using var _ = Process.Start(start);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox(IntPtr.Zero, "启动失败：" + ex.Message, "FH6 工具箱", MB_ICONERROR);
            return 2;
        }
    }
}
