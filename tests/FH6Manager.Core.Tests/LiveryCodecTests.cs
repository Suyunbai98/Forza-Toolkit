using System.Buffers.Binary;
using System.Text;
using FH6Manager.Core.Codecs;
using Xunit;

namespace FH6Manager.Core.Tests;

public class LiveryCodecTests
{
    private static byte[] BuildPayload(int car)
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("vlrc"));
        ms.Write(BitConverter.GetBytes(2u));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(BitConverter.GetBytes((uint)car));
        ms.Write(BitConverter.GetBytes(0u));
        ms.Write(new byte[2]);

        void Chunk(string tag, int size)
        {
            ms.Write(Encoding.ASCII.GetBytes(tag));
            ms.Write(BitConverter.GetBytes(size));
            ms.Write(new byte[size]);
        }

        Chunk("yrvl", 19);
        Chunk("gyvl", 32);
        return ms.ToArray();
    }

    [Fact]
    public void EnvelopeRoundTrips()
    {
        var payload = BuildPayload(295);
        var file = LiveryCodec.EncodeEnvelope(payload);

        Assert.True(LiveryCodec.TryDecodeEnvelope(file, out var envelope, out var error), error);
        Assert.NotNull(envelope);
        Assert.Equal((uint)payload.Length, envelope!.UncompressedLength);
        Assert.Equal(payload, envelope.Payload);
    }

    [Fact]
    public void ParsesChunksAndCarOrdinal()
    {
        var doc = LiveryCodec.Parse(BuildPayload(295));
        Assert.Equal(2u, doc.Header.Version);
        Assert.Equal(295, doc.Header.CarOrdinal!.Value);
        Assert.Equal(2, doc.Tags.Count);
        Assert.Equal("yrvl", doc.Tags[0].Tag);
        Assert.Equal("gyvl", doc.Tags[1].Tag);
    }

    [Fact]
    public void RejectsDecompressedPayloadBeyondDeclaredLength()
    {
        var payload = BuildPayload(295);
        var file = LiveryCodec.EncodeEnvelope(payload);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), 10); // 谎报解压长度

        Assert.False(LiveryCodec.TryDecodeEnvelope(file, out _, out var error));
        Assert.Contains("超过大小上限", error);
    }

    [Fact]
    public void RejectsImplausibleUncompressedLength()
    {
        var file = LiveryCodec.EncodeEnvelope(BuildPayload(1));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), LiveryCodec.MaxPayloadBytes + 1);

        Assert.False(LiveryCodec.TryDecodeEnvelope(file, out _, out var error));
        Assert.Contains("implausible uncompressed", error);
    }

    [Fact]
    public void RejectsBadMagic()
    {
        var payload = BuildPayload(1);
        payload[0] = (byte)'x';
        Assert.Throws<FormatException>(() => LiveryCodec.Parse(payload));
    }
}
