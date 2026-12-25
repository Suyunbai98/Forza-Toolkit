using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using FH6Manager.Core.Save;

namespace FH6Manager.Cli.Commands;

/// <summary>各命令共享的参数解析、存档定位与文本格式化。</summary>
internal static class CliSupport
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static SaveLocation ResolveLocation(string[] args, out string? error)
    {
        error = null;
        var rootIndex = Array.IndexOf(args, "--root");
        if (rootIndex >= 0 && rootIndex + 1 < args.Length)
        {
            var root = args[rootIndex + 1];
            if (!Directory.Exists(root))
            {
                error = $"存档目录不存在: {root}";
                return null!;
            }

            var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var parent = Directory.GetParent(fullRoot)?.FullName ?? fullRoot;
            return new SaveLocation
            {
                ContainersRoot = fullRoot,
                PgsUserRoot = parent,
                CurrentLink = parent,
                VersionFolder = "manual",
            };
        }

        var location = SaveLocator.DiscoverDefault();
        if (location is null)
        {
            error = "未找到 FH6 存档。请确认游戏已运行过，或用 --root 指定 ContainersRoot。";
            return null!;
        }

        return location;
    }

    public static string? GetOption(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static string? DefaultOutDir(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--")) { i++; continue; }
            return args[i];
        }

        return null;
    }

    public static List<string> CollectPositionals(string[] args, string[] valueOptions)
    {
        var list = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--"))
            {
                if (valueOptions.Contains(a)) i++;
                continue;
            }

            list.Add(a);
        }

        return list;
    }

    public static string HexPreview(byte[] data, int n)
    {
        var take = Math.Min(n, data.Length);
        var sb = new StringBuilder(take * 3);
        for (var i = 0; i < take; i++)
        {
            sb.Append(data[i].ToString("x2"));
            if (i % 16 == 15) sb.Append(' ');
        }

        return sb.ToString().Trim() + (data.Length > take ? $" … (+{data.Length - take}B)" : "");
    }

    public static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string FormatBytes(long? bytes)
    {
        if (bytes is null) return "-";
        double v = bytes.Value;
        string[] units = ["B", "KB", "MB", "GB"];
        var unit = 0;
        while (v >= 1024 && unit < units.Length - 1) { v /= 1024; unit++; }
        return $"{v:0.#}{units[unit]}";
    }
}
