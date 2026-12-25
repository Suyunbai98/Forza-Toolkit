using System.Buffers.Binary;
using System.Text;
using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class ThumbnailCacheManifestTests
{
    private const string Token = "abcdefghjkmnpqrstvwxyz0123";

    private static byte[] BuildManifest(string[] firstNames, string[] registryNames, uint registryVersion = 1)
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void Name(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            U32((uint)bytes.Length);
            ms.Write(bytes);
        }

        U32(2);
        U32((uint)firstNames.Length);
        foreach (var name in firstNames)
        {
            Name(name);
            ms.Write(new byte[16]); // GUID
        }

        U32(registryVersion);
        ms.Write(BitConverter.GetBytes(0x1122334455667788UL));
        U32((uint)registryNames.Length);
        foreach (var name in registryNames) Name(name);

        return ms.ToArray();
    }

    private static string Logical(string token, int car = 123) =>
        $"{car}_0123456789abcdefu{token}_bigThumb.webp";

    [Fact]
    public void EncodesSixteenByteTailToCrockfordBase32()
    {
        var zeros = ThumbnailCacheManifest.EncodeLiveryToken(new byte[16]);
        Assert.Equal(26, zeros.Length);
        Assert.Equal(new string('0', 26), zeros);

        var ff = ThumbnailCacheManifest.EncodeLiveryToken(Enumerable.Repeat((byte)0xFF, 16).ToArray());
        Assert.Equal(26, ff.Length);
        Assert.Equal(new string('z', 25) + "w", ff);

        Assert.Equal(string.Empty, ThumbnailCacheManifest.EncodeLiveryToken(new byte[15]));

        var sample = ThumbnailCacheManifest.EncodeLiveryToken(Enumerable.Range(0, 16).Select(i => (byte)i).ToArray());
        Assert.Equal(26, sample.Length);
        Assert.DoesNotContain('i', sample);
        Assert.DoesNotContain('l', sample);
        Assert.DoesNotContain('o', sample);
        Assert.DoesNotContain('u', sample);
        Assert.All(sample, c => Assert.Contains(c, "0123456789abcdefghjkmnpqrstvwxyz"));
    }

    [Fact]
    public void ParsesOnlyRegistryTableAndIgnoresBmAndFirstTableTokens()
    {
        var first = new[]
        {
            "123_0123456789abcdefbm12_bigThumb.webp",
            Logical("zzzzzzzzzzzzzzzzzzzzzzzzzz"), // 第一表即使长得像 uToken 也不应纳入
            "junk",
        };
        var registry = new[]
        {
            "123_0123456789abcdefbm12_bigThumb.webp",
            Logical(Token),
            Logical(Token, 250),
        };

        var result = ThumbnailCacheManifest.ParseAppliedTokens(BuildManifest(first, registry));

        Assert.True(result.Available);
        Assert.Null(result.Error);
        Assert.Single(result.AppliedTokens);
        Assert.Contains(Token, result.AppliedTokens);
    }

    [Fact]
    public void AcceptsRegistryVersionTwoUsedByCurrentFh6Manifest()
    {
        var result = ThumbnailCacheManifest.ParseAppliedTokens(
            BuildManifest([Logical(Token)], [Logical(Token)], registryVersion: 2));

        Assert.True(result.Available);
        Assert.Contains(Token, result.AppliedTokens);
    }

    [Fact]
    public void MalformedOrTruncatedManifestsDegradeWithoutThrowing()
    {
        var valid = BuildManifest([Logical(Token)], [Logical(Token)]);

        var shortData = ThumbnailCacheManifest.ParseAppliedTokens(new byte[3]);
        Assert.False(shortData.Available);

        var badVersion = valid.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(badVersion, 3);
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(badVersion).Available);

        var truncated = valid.AsSpan(0, valid.Length - 8).ToArray();
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(truncated).Available);

        var noRegistry = valid.AsSpan(0, 8 + 4 + 1 + 16).ToArray(); // only header + 1 bogus partial first record
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(noRegistry).Available);
    }

    [Fact]
    public void EmptyRegistryIsUnavailableNotUnapplied()
    {
        var result = ThumbnailCacheManifest.ParseAppliedTokens(BuildManifest([], []));
        Assert.False(result.Available);
        Assert.Empty(result.AppliedTokens);
    }

    [Fact]
    public void BmOnlyRegistryIsUnavailable()
    {
        var result = ThumbnailCacheManifest.ParseAppliedTokens(
            BuildManifest([], ["123_0123456789abcdefbm12_bigThumb.webp"]));
        Assert.False(result.Available);
        Assert.Contains("注册表未包含有效涂装条目", result.Error);
    }
}
