using System.Buffers.Binary;
using System.Text;
using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class LiveryLayersTests
{
    [Fact]
    public void SumsYrvlStatsAfterGyvl()
    {
        // 26 字节 vlrc 头 + artworkSize(4) + gyvl + artwork(8) + yrvl 统计 + 两个计数 + 第二个 yrvl
        var payload = new List<byte>();
        payload.AddRange(Encoding.ASCII.GetBytes("vlrc"));
        payload.AddRange(new byte[22]);

        var artworkSizeAt = payload.Count;
        payload.AddRange(new byte[4]);                 // artworkSize 占位
        var gyvlAt = payload.Count;
        payload.AddRange(Encoding.ASCII.GetBytes("gyvl"));
        payload.AddRange(new byte[8]);                 // artwork 体节

        var statsAt = payload.Count;
        payload.AddRange(Encoding.ASCII.GetBytes("yrvl"));
        payload.AddRange(BitConverter.GetBytes(100u));
        payload.AddRange(BitConverter.GetBytes(23u));
        payload.AddRange(Encoding.ASCII.GetBytes("yrvl"));
        payload.AddRange(new byte[8]);

        BinaryPrimitives.WriteUInt32LittleEndian(
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(payload)[artworkSizeAt..], (uint)(statsAt - gyvlAt));

        Assert.Equal(123, LiveryLayers.TryCount(payload.ToArray()));
    }

    [Fact]
    public void ReturnsNullWithoutStats()
    {
        var payload = new byte[64];
        Encoding.ASCII.GetBytes("vlrc").CopyTo(payload, 0);
        Assert.Null(LiveryLayers.TryCount(payload));
    }
}
