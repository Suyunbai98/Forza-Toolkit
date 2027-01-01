using System.Reflection;
using System.Text;

namespace FH6Manager.Core.Updates;

/// <summary>
/// 轻量语义化版本（兼容 v/V 前缀、2–4 段数字版本、SemVer 预发布标签与 +buildMetadata 剥离）。
/// 相等与排序判定完全忽略 BuildMetadata。
/// </summary>
public readonly struct AppVersion : IEquatable<AppVersion>, IComparable<AppVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public int Revision { get; }
    public string? PreRelease { get; }
    public string? BuildMetadata { get; }
    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    public AppVersion(int major, int minor, int patch, int revision = 0, string? preRelease = null, string? buildMetadata = null)
    {
        if (major < 0 || minor < 0 || patch < 0 || revision < 0)
            throw new ArgumentOutOfRangeException(nameof(major), "版本号数字段不能为负数。");

        if (!string.IsNullOrEmpty(preRelease) && !IsValidPreRelease(preRelease))
            throw new ArgumentException($"无效的预发布标签：{preRelease}", nameof(preRelease));

        if (!string.IsNullOrEmpty(buildMetadata) && !IsValidBuildMetadata(buildMetadata))
            throw new ArgumentException($"无效的构建元数据：{buildMetadata}", nameof(buildMetadata));

        Major = major;
        Minor = minor;
        Patch = patch;
        Revision = revision;
        PreRelease = string.IsNullOrEmpty(preRelease) ? null : preRelease;
        BuildMetadata = string.IsNullOrEmpty(buildMetadata) ? null : buildMetadata;
    }

    public static AppVersion Parse(string raw)
    {
        if (!TryParse(raw, out var version))
            throw new FormatException($"无效的版本号格式：{raw}");

        return version;
    }

    public static bool TryParse(string? raw, out AppVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var span = raw.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V'))
            span = span[1..];

        if (span.Length == 0) return false;

        string? build = null;
        var plusIndex = span.IndexOf('+');
        if (plusIndex >= 0)
        {
            var buildSpan = span[(plusIndex + 1)..];
            if (buildSpan.Length == 0) return false;
            build = buildSpan.ToString();
            if (!IsValidBuildMetadata(build)) return false;
            span = span[..plusIndex];
        }

        string? pre = null;
        var dashIndex = span.IndexOf('-');
        if (dashIndex >= 0)
        {
            var preSpan = span[(dashIndex + 1)..];
            if (preSpan.Length == 0) return false;
            pre = preSpan.ToString();
            if (!IsValidPreRelease(pre)) return false;
            span = span[..dashIndex];
        }

        var parts = span.ToString().Split('.');
        if (parts.Length is < 2 or > 4) return false;

        Span<int> nums = stackalloc int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length == 0) return false;
            foreach (var ch in p)
            {
                if (ch is < '0' or > '9') return false;
            }

            if (!int.TryParse(p, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out nums[i]))
                return false;
        }

        version = new AppVersion(nums[0], nums[1], nums[2], nums[3], pre, build);
        return true;
    }

    public static AppVersion GetCurrentVersion(Assembly? assembly = null)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParse(info, out var parsedInfo))
            return parsedInfo;

        var asmVersion = asm.GetName().Version;
        if (asmVersion is not null)
        {
            return new AppVersion(
                Math.Max(0, asmVersion.Major),
                Math.Max(0, asmVersion.Minor),
                Math.Max(0, asmVersion.Build),
                Math.Max(0, asmVersion.Revision));
        }

        return new AppVersion(0, 0, 0);
    }

    public int CompareTo(AppVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;
        c = Revision.CompareTo(other.Revision);
        if (c != 0) return c;

        // 正式版 > 预发布版
        if (PreRelease is null && other.PreRelease is null) return 0;
        if (PreRelease is null) return 1;
        if (other.PreRelease is null) return -1;

        var left = PreRelease.Split('.');
        var right = other.PreRelease.Split('.');
        var minLen = Math.Min(left.Length, right.Length);

        for (var i = 0; i < minLen; i++)
        {
            var l = left[i];
            var r = right[i];
            if (string.Equals(l, r, StringComparison.Ordinal)) continue;

            var lNum = IsDigitsOnly(l);
            var rNum = IsDigitsOnly(r);

            if (lNum && rNum)
            {
                if (l.Length != r.Length)
                {
                    var lTrim = l.TrimStart('0');
                    var rTrim = r.TrimStart('0');
                    if (lTrim.Length != rTrim.Length)
                        return lTrim.Length.CompareTo(rTrim.Length);
                    var cmp = string.Compare(lTrim, rTrim, StringComparison.Ordinal);
                    if (cmp != 0) return cmp;
                }
                else
                {
                    return string.Compare(l, r, StringComparison.Ordinal);
                }

                continue;
            }

            if (lNum) return -1; // 数字段 < 字母段
            if (rNum) return 1;

            return string.Compare(l, r, StringComparison.Ordinal);
        }

        return left.Length.CompareTo(right.Length);
    }

    public bool Equals(AppVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is AppVersion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        hash.Add(Revision);
        hash.Add(PreRelease, StringComparer.Ordinal is not null ? StringComparer.Ordinal : null);
        return hash.ToHashCode();
    }

    public string ToDisplayString() => "V" + ToString();

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Major).Append('.').Append(Minor).Append('.').Append(Patch);
        if (Revision > 0)
            sb.Append('.').Append(Revision);
        if (PreRelease is not null)
            sb.Append('-').Append(PreRelease);
        return sb.ToString();
    }

    public static bool operator ==(AppVersion left, AppVersion right) => left.Equals(right);
    public static bool operator !=(AppVersion left, AppVersion right) => !left.Equals(right);
    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;
    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;
    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    private static bool IsValidPreRelease(string preRelease)
    {
        var segments = preRelease.Split('.');
        if (segments.Length == 0) return false;
        foreach (var seg in segments)
        {
            if (seg.Length == 0) return false;
            var allDigits = true;
            foreach (var ch in seg)
            {
                var ok = (ch is >= '0' and <= '9') ||
                         (ch is >= 'a' and <= 'z') ||
                         (ch is >= 'A' and <= 'Z') ||
                         ch == '-';
                if (!ok) return false;
                if (ch is < '0' or > '9') allDigits = false;
            }
            // SemVer 2.0.0：纯数字预发布段不得包含前导零（如 01），确保 Equals 与 GetHashCode 严格一致
            if (allDigits && seg.Length > 1 && seg[0] == '0') return false;
        }

        return true;
    }

    private static bool IsValidBuildMetadata(string buildMetadata)
    {
        var segments = buildMetadata.Split('.');
        if (segments.Length == 0) return false;
        foreach (var seg in segments)
        {
            if (seg.Length == 0) return false;
            foreach (var ch in seg)
            {
                var ok = (ch is >= '0' and <= '9') ||
                         (ch is >= 'a' and <= 'z') ||
                         (ch is >= 'A' and <= 'Z') ||
                         ch == '-';
                if (!ok) return false;
            }
        }

        return true;
    }

    private static bool IsDigitsOnly(string s)
    {
        if (s.Length == 0) return false;
        foreach (var ch in s)
        {
            if (ch is < '0' or > '9') return false;
        }

        return true;
    }
}
