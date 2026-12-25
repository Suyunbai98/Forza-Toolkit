using System.Text;
using FH6Manager.Core.Save;
using Xunit;

namespace FH6Manager.Core.Tests;

public class SaveHeaderTests
{
    [Fact]
    public void ParsesNameAuthorAndDate()
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));
        void Str(string s) { U32((uint)s.Length); ms.Write(Encoding.Unicode.GetBytes(s)); }

        U32(7);
        Str("S1 Dirt & CC Power Meta");
        U32(0); // 无描述
        U16(2026); U16(5); U16(0); U16(12); U16(10); U16(30); U16(0); U16(0);
        U32(1);
        ms.Write(new byte[] { 0x17, 0x65, 0x60, 0x02, 0x00, 0x00 });
        U16(9);
        Str("Rocklxd");
        ms.Write(new byte[8]);

        var header = SaveHeader.Parse(ms.ToArray());
        Assert.True(header.IsParsed, header.ParseError);
        Assert.Equal("S1 Dirt & CC Power Meta", header.DisplayName);
        Assert.Equal("Rocklxd", header.Author);
        Assert.Equal(new DateTime(2026, 5, 12, 10, 30, 0), header.CreatedAt!.Value.DateTime);
    }

    [Fact]
    public void ExtractsShiftedGuidConsistentWithLiveryToken()
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));
        void Str(string s) { U32((uint)s.Length); ms.Write(Encoding.Unicode.GetBytes(s)); }

        U32(7);
        Str("Test Livery");
        U32(0);
        U16(2026); U16(12); U16(0); U16(20); U16(11); U16(33); U16(52); U16(0);
        U32(1);
        ms.Write(new byte[6]);
        U16(9);
        Str("Author");
        byte[] guidBytes =
        [
            0x3f, 0xe1, 0xce, 0xbc, 0x13, 0x39, 0x77, 0x43,
            0xb4, 0x71, 0x27, 0xfd, 0x40, 0x45, 0x4c, 0x35,
        ];
        ms.Write(guidBytes);
        ms.Write(new byte[14]); // 14 字节零填充尾部

        var header = SaveHeader.Parse(ms.ToArray());
        Assert.True(header.IsParsed, header.ParseError);
        Assert.Equal(new Guid(guidBytes).ToString("D").ToUpperInvariant(), header.Guid);
        Assert.Equal("7zgwxf0k75vm7d3h4zym0hac6m", header.LiveryToken);
    }

    [Fact]
    public void OversizedStringLengthFallsBackCleanlyWithoutMisalignedFields()
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));

        U32(7);
        U32(900); // 超过 512 字符上限，旧代码会静默截断到 512 导致后续字段错位读出伪造数据
        ms.Write(new byte[900 * 2]);
        U32(0);
        U16(2026); U16(5); U16(0); U16(12); U16(10); U16(30); U16(0); U16(0);
        U32(1);
        ms.Write(new byte[6]);
        U16(9);
        U32(0);

        var header = SaveHeader.Parse(ms.ToArray());
        Assert.False(header.IsParsed);
        Assert.Null(header.DisplayName);
        Assert.Null(header.Author);
        Assert.NotNull(header.ParseError);
        Assert.Contains("out of bounds", header.ParseError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GarbageDoesNotThrow()
    {
        var header = SaveHeader.Parse(new byte[] { 1, 2, 3 });
        Assert.False(header.IsParsed);
        Assert.NotNull(header.ParseError);
    }
}
