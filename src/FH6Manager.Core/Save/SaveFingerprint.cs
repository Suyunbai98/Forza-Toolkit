using System.Security.Cryptography;
using System.Text;

namespace FH6Manager.Core.Save;

/// <summary>存档指纹：SaveVersion GUID + 容器集合哈希，用于判断备份/写入是否兼容。</summary>
public static class SaveFingerprint
{
    public static string Compute(string? saveVersion, IEnumerable<SaveContainer> containers)
    {
        var sb = new StringBuilder();
        sb.Append(saveVersion ?? "noversion").Append('\n');
        // 只依赖结构与大小，保证 —— 与是否计算哈希无关，指纹稳定
        foreach (var c in containers.OrderBy(c => c.Name, StringComparer.Ordinal))
            sb.Append(c.Name).Append('|').Append(c.TotalBytes).Append('\n');

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant()[..32];
    }
}
