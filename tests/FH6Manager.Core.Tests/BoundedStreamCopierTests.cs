using FH6Manager.Core.IO;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class BoundedStreamCopierTests
{
    [Fact]
    public void CopiesWithinLimit()
    {
        using var input = new MemoryStream(new byte[1000]);
        using var output = new MemoryStream();

        var written = BoundedStreamCopier.Copy(input, output, 1000, "test");

        Assert.Equal(1000, written);
        Assert.Equal(1000, output.Length);
    }

    [Fact]
    public void ThrowsImmediatelyWhenLimitExceeded()
    {
        using var input = new MemoryStream(new byte[1001]);
        using var output = new MemoryStream();

        var ex = Assert.Throws<InvalidDataException>(
            () => BoundedStreamCopier.Copy(input, output, 1000, "条目 a.bin"));

        Assert.Contains("条目 a.bin", ex.Message);
        Assert.Contains("超过大小上限 1000", ex.Message);
        Assert.Equal(0, output.Length); // 超限块不写入
    }

    [Fact]
    public async Task CopyAsyncRespectsLimit()
    {
        await using var input = new MemoryStream(new byte[100]);
        await using var output = new MemoryStream();

        var written = await BoundedStreamCopier.CopyAsync(input, output, 100, "async");
        Assert.Equal(100, written);
        Assert.Equal(100, output.Length);

        await using var tooLarge = new MemoryStream(new byte[101]);
        await using var sink = new MemoryStream();
        var ex = await Assert.ThrowsAsync<InvalidDataException>(
            () => BoundedStreamCopier.CopyAsync(tooLarge, sink, 100, "async"));
        Assert.Contains("超过大小上限 100", ex.Message);
    }

    [Fact]
    public void ReadAllRespectsLimit()
    {
        using var input = new MemoryStream(new byte[10]);
        var data = BoundedStreamCopier.ReadAll(input, 10, "test");
        Assert.Equal(10, data.Length);

        using var tooLarge = new MemoryStream(new byte[11]);
        Assert.Throws<InvalidDataException>(() => BoundedStreamCopier.ReadAll(tooLarge, 10, "test"));
    }
}
