using System.Buffers.Binary;
using System.Text;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Save;
using FH6Manager.Core.Tuning;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class TuningLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fh6tune_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ReadsTuningWithCarIdFromData()
    {
        var name = "Tuning_0123_20260102030405";
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);

        var data = new byte[598];
        data[0] = 3;            // version
        data[1] = 1;            // variant
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), 123); // car id (与目录一致)
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(6), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 1);
        File.WriteAllBytes(Path.Combine(dir, "Data"), data);
        File.WriteAllBytes(Path.Combine(dir, "header"), BuildHeader("Test Tune", "Tester"));
        File.WriteAllBytes(Path.Combine(dir, "Thumb.png"), [1, 2, 3]);

        Assert.True(TuningLibrary.TryRead(dir, CarCatalog.Empty, out var item, out var error), error);
        Assert.Equal("Test Tune", item.DisplayTitle);
        Assert.Equal("Tester", item.Author);
        Assert.Equal(123, item.CarId);
        Assert.Equal(123, item.ContainerCarId);
        Assert.False(item.CarIdMismatch);
        Assert.Equal(598, item.PayloadBytes);
        Assert.Equal(3, item.DataVersion);
    }

    [Fact]
    public void DetectsCarIdMismatch()
    {
        var name = "Tuning_0999_20260102030405";
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);

        var data = new byte[598];
        data[0] = 3;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), 123);
        File.WriteAllBytes(Path.Combine(dir, "Data"), data);
        File.WriteAllBytes(Path.Combine(dir, "header"), BuildHeader("Mismatch", "Tester"));

        Assert.True(TuningLibrary.TryRead(dir, CarCatalog.Empty, out var item, out _));
        Assert.Equal(123, item.CarId);
        Assert.Equal(999, item.ContainerCarId);
        Assert.True(item.CarIdMismatch);
    }

    [Theory]
    [InlineData("Tuning_0123_20260102030405", true)]
    [InlineData("Tuning_123_20260102030405", false)]
    [InlineData("Livery_0123_20260102030405", false)]
    public void NamePatternIsStrict(string name, bool expected)
    {
        Assert.Equal(expected, TuningLibrary.TryParseName(name, out _, out _));
    }

    private static byte[] BuildHeader(string title, string author)
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void U16(ushort v) => ms.Write(BitConverter.GetBytes(v));
        void Str(string s) { U32((uint)s.Length); ms.Write(Encoding.Unicode.GetBytes(s)); }

        U32(7);
        Str(title);
        U32(0);
        U16(2026); U16(1); U16(0); U16(2); U16(3); U16(4); U16(0); U16(0);
        U32(1);
        ms.Write(new byte[6]);
        U16(9);
        Str(author);
        ms.Write(new byte[8]);
        return ms.ToArray();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }
}
