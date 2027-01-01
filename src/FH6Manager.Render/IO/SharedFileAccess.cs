using System.IO.Compression;

namespace FH6Manager.Render.IO;

/// <summary>
/// 共享只读文件访问辅助：统一使用 FileShare.ReadWrite | FileShare.Delete，
/// 确保游戏运行期间读取本地车模 ZIP / C_livery / Vinyls.zip 不触发共享冲突。
/// </summary>
public static class SharedFileAccess
{
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public static ZipArchive OpenZipRead(string path) =>
        new(OpenRead(path), ZipArchiveMode.Read, leaveOpen: false);

    public static byte[] ReadAllBytes(string path)
    {
        using var fs = OpenRead(path);
        var capacity = fs.CanSeek && fs.Length is > 0 and <= int.MaxValue ? (int)fs.Length : 0;
        using var ms = new MemoryStream(capacity);
        fs.CopyTo(ms);
        return ms.ToArray();
    }
}
