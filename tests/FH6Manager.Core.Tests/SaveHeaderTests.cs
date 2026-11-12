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
    public void GarbageDoesNotThrow()
    {
        var header = SaveHeader.Parse(new byte[] { 1, 2, 3 });
        Assert.False(header.IsParsed);
        Assert.NotNull(header.ParseError);
    }
}
