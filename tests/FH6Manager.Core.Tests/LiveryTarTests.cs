using System.Formats.Tar;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Codecs;
using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class LiveryTarTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6tar_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ReadsTarArchive()
    {
        var name = "Livery_0123_20260102030405";
        var dir = Path.Combine(_root, "src", name);
        Directory.CreateDirectory(dir);

        var payload = new MemoryStream();
        payload.Write(System.Text.Encoding.ASCII.GetBytes("vlrc"));
        payload.Write(BitConverter.GetBytes(2u));
        payload.Write(BitConverter.GetBytes(1u));
        payload.Write(BitConverter.GetBytes(0u));
        payload.Write(BitConverter.GetBytes(123u));
        payload.Write(BitConverter.GetBytes(0u));
        payload.Write(new byte[2]);

        File.WriteAllBytes(Path.Combine(dir, "C_livery"), LiveryCodec.EncodeEnvelope(payload.ToArray()));
        File.WriteAllBytes(Path.Combine(dir, "header"), BuildHeader());
        File.WriteAllBytes(Path.Combine(dir, "bigThumb.webp"), [9, 9]);

        var tar = Path.Combine(_root, "sample.tar");
        TarFile.CreateFromDirectory(dir, tar, includeBaseDirectory: true);

        var read = LiveryArchive.Read(tar);
        Assert.Empty(read.Errors);
        var package = Assert.Single(read.Packages);
        Assert.Equal(name, package.FolderName);
        Assert.Equal(123, package.CarId);
        Assert.Equal(3, package.Files.Count);
    }

    private static byte[] BuildHeader()
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));
        void Str(string s) { U32((uint)s.Length); ms.Write(System.Text.Encoding.Unicode.GetBytes(s)); }

        U32(7);
        Str("Tar Livery");
        U32(0);
        U16(2026); U16(1); U16(0); U16(2); U16(3); U16(4); U16(0); U16(0);
        U32(1);
        ms.Write(new byte[6]);
        U16(9);
        Str("Tester");
        ms.Write(new byte[8]);
        return ms.ToArray();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
