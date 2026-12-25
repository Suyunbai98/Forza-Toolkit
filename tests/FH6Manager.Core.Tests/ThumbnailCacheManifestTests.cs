using System.Buffers.Binary;
using System.Text;
using FH6Manager.Core.Livery;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class ThumbnailCacheManifestTests
{
    private const string Token = "abcdefghjkmnpqrstvwxyz0123";
    private const string Token2 = "1234567890abcdefghjkmnpqrs";
    private const string Token3 = "zxywvtsrqpnmkjhgfedcba9876";

    private static byte[] BuildManifest(
        string[] firstNames,
        string[][] registryBuckets,
        string[]? table3LruNames = null)
    {
        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void Name(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            U32((uint)bytes.Length);
            ms.Write(bytes);
        }

        // 第一表（物化缓存表）
        U32(2);
        U32((uint)firstNames.Length);
        foreach (var name in firstNames)
        {
            Name(name);
            ms.Write(new byte[16]); // GUID
        }

        // 第二表（多账号分桶在册注册表）
        U32((uint)registryBuckets.Length);
        for (var b = 0; b < registryBuckets.Length; b++)
        {
            var bucket = registryBuckets[b];
            ms.Write(BitConverter.GetBytes(0x1122334455667788UL + (ulong)b)); // u64 XUID
            U32((uint)bucket.Length);
            foreach (var name in bucket) Name(name);
        }

        // 第三表（缓存 LRU 顺序表，不可并入已喷涂判定）
        if (table3LruNames is not null)
        {
            U32((uint)table3LruNames.Length);
            foreach (var name in table3LruNames) Name(name);
        }

        return ms.ToArray();
    }

    private static string Logical(string token, int car = 123) =>
        $"{car}_0123456789abcdefu{token}_bigThumb.webp";

    [Fact]
    public void EncodesSixteenByteTailToCrockfordBase32()
    {
        // 全 0 不应编码成 "0000...0000"，应返回空串
        Assert.Equal(string.Empty, ThumbnailCacheManifest.EncodeLiveryToken(new byte[16]));
        Assert.Equal(string.Empty, ThumbnailCacheManifest.EncodeLiveryToken(new byte[64]));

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
    public void EncodesShiftedContentGuidWhenHeaderHasFourteenByteZeroTrailer()
    {
        // 实机验证样本（Livery_3698_20261220113352，总长 153 字节，GUID 位于 [^30..^14]，末尾 14 字节为 0x00）
        byte[] guidBytes =
        [
            0x3f, 0xe1, 0xce, 0xbc, 0x13, 0x39, 0x77, 0x43,
            0xb4, 0x71, 0x27, 0xfd, 0x40, 0x45, 0x4c, 0x35,
        ];
        var header = new byte[153];
        header[0] = 0x07;
        Array.Copy(guidBytes, 0, header, header.Length - 30, 16);

        Assert.True(ThumbnailCacheManifest.TrySliceContentGuid(header, out var sliced));
        Assert.Equal(guidBytes, sliced.ToArray());
        Assert.Equal("7zgwxf0k75vm7d3h4zym0hac6m", ThumbnailCacheManifest.EncodeLiveryToken(header));
    }

    private static byte[] BuildAnchoredHeader(
        int prefixLen, byte[]? guid1, uint layerCount, int carId, byte[] guid2, byte[]? trailer = null)
    {
        var ms = new MemoryStream();
        ms.Write(new byte[prefixLen]);
        if (guid1 is not null) ms.Write(guid1);
        ms.Write([0x01, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]); // 9B marker
        ms.Write(BitConverter.GetBytes(layerCount));
        ms.Write(BitConverter.GetBytes((uint)carId));
        ms.Write(guid2);
        if (trailer is not null) ms.Write(trailer);
        return ms.ToArray();
    }

    [Fact]
    public void ExtractLiveryTokensExtractsBothGuidsWithZeroByteTrailer()
    {
        byte[] guid1 = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff, 0x01];
        byte[] guid2 = [0x3f, 0xe1, 0xce, 0xbc, 0x13, 0x39, 0x77, 0x43, 0xb4, 0x71, 0x27, 0xfd, 0x40, 0x45, 0x4c, 0x35];
        const int afterAuthor = 48;
        var header = BuildAnchoredHeader(afterAuthor, guid1, layerCount: 120, carId: 3698, guid2);

        // 确认 GUID #1 距末尾 49B，GUID #2 距末尾 16B
        Assert.Equal(guid1, header[^49..^33]);
        Assert.Equal(guid2, header[^16..]);

        var tokens = ThumbnailCacheManifest.ExtractLiveryTokens(header, afterAuthor, 3698);

        Assert.Equal(2, tokens.Count);
        Assert.Equal(ThumbnailCacheManifest.EncodeGuid16(guid2), tokens[0]);
        Assert.Equal(ThumbnailCacheManifest.EncodeGuid16(guid1), tokens[1]);
    }

    [Fact]
    public void ExtractLiveryTokensHandlesTwoByteTrailer()
    {
        byte[] guid1 = [0xaa, 0xbb, 0xcc, 0xdd, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0a, 0x0b, 0x0c];
        byte[] guid2 = [0xfe, 0xdc, 0xba, 0x98, 0x76, 0x54, 0x32, 0x10, 0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70, 0x80];
        const int afterAuthor = 40;
        var header = BuildAnchoredHeader(afterAuthor, guid1, layerCount: 55, carId: 1234, guid2, trailer: [0x01, 0x00]);

        // GUID #2 距末尾 18B
        Assert.Equal(guid2, header[^18..^2]);

        var tokens = ThumbnailCacheManifest.ExtractLiveryTokens(header, afterAuthor, 1234);

        Assert.Equal(2, tokens.Count);
        Assert.Contains(ThumbnailCacheManifest.EncodeGuid16(guid2), tokens);
        Assert.Contains(ThumbnailCacheManifest.EncodeGuid16(guid1), tokens);
    }

    [Fact]
    public void ExtractLiveryTokensHandlesFourteenByteZeroTrailerWithoutMixingZeros()
    {
        byte[] guid2 =
        [
            0x3f, 0xe1, 0xce, 0xbc, 0x13, 0x39, 0x77, 0x43,
            0xb4, 0x71, 0x27, 0xfd, 0x40, 0x45, 0x4c, 0x35,
        ];
        const int afterAuthor = 60;
        var header = BuildAnchoredHeader(afterAuthor, guid1: new byte[16], layerCount: 200, carId: 3698, guid2, trailer: new byte[14]);

        // GUID #2 距末尾 30B
        Assert.Equal(guid2, header[^30..^14]);

        var tokens = ThumbnailCacheManifest.ExtractLiveryTokens(header, afterAuthor, 3698);

        var single = Assert.Single(tokens);
        Assert.Equal("7zgwxf0k75vm7d3h4zym0hac6m", single);
    }

    [Fact]
    public void ExtractLiveryTokensFallsBackWithoutAnchorAndFiltersAllZero()
    {
        byte[] guid =
        [
            0x3f, 0xe1, 0xce, 0xbc, 0x13, 0x39, 0x77, 0x43,
            0xb4, 0x71, 0x27, 0xfd, 0x40, 0x45, 0x4c, 0x35,
        ];

        // 1) 无锚点 + 14B 零填充 -> 兜底 [^30..^14]
        var shiftedNoAnchor = new byte[80];
        Array.Copy(guid, 0, shiftedNoAnchor, shiftedNoAnchor.Length - 30, 16);
        var shiftedTokens = ThumbnailCacheManifest.ExtractLiveryTokens(shiftedNoAnchor, 20, 3698);
        Assert.Equal(["7zgwxf0k75vm7d3h4zym0hac6m"], shiftedTokens);

        // 2) 无锚点 + 常规末尾 16B -> 兜底 [^16..]
        var tailNoAnchor = new byte[80];
        Array.Copy(guid, 0, tailNoAnchor, tailNoAnchor.Length - 16, 16);
        var tailTokens = ThumbnailCacheManifest.ExtractLiveryTokens(tailNoAnchor, 20, 3698);
        Assert.Equal(["7zgwxf0k75vm7d3h4zym0hac6m"], tailTokens);

        // 3) 全 16 字节 0x00 -> 返回空列表
        Assert.Empty(ThumbnailCacheManifest.ExtractLiveryTokens(new byte[16], 0, 3698));
        Assert.Empty(ThumbnailCacheManifest.ExtractLiveryTokens(new byte[80], 20, 3698));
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

        var result = ThumbnailCacheManifest.ParseAppliedTokens(BuildManifest(first, [registry]));

        Assert.True(result.Available);
        Assert.Null(result.Error);
        Assert.Single(result.AppliedTokens);
        Assert.Contains(Token, result.AppliedTokens);
    }

    [Fact]
    public void MergesMultipleAccountBucketsAndIsolatesTable3LruEntries()
    {
        var table3Only = "mmmmmmmmmmmmmmmmmmmmmmmmmm";

        // bucketCount = 2 + Table 3 LRU
        var twoBucketData = BuildManifest(
            firstNames: [Logical(table3Only)],
            registryBuckets:
            [
                ["123_0123456789abcdefbm12_bigThumb.webp", Logical(Token)],
                [Logical(Token2, 456)],
            ],
            table3LruNames: [Logical(table3Only, 999), Logical(Token)]);

        var twoResult = ThumbnailCacheManifest.ParseAppliedTokens(twoBucketData);
        Assert.True(twoResult.Available);
        Assert.Null(twoResult.Error);
        Assert.Equal(2, twoResult.AppliedTokens.Count);
        Assert.Contains(Token, twoResult.AppliedTokens);
        Assert.Contains(Token2, twoResult.AppliedTokens);
        Assert.DoesNotContain(table3Only, twoResult.AppliedTokens);

        // bucketCount = 3 + Table 3 LRU
        var threeBucketData = BuildManifest(
            firstNames: [Logical(table3Only)],
            registryBuckets:
            [
                [Logical(Token)],
                [Logical(Token2, 456)],
                ["789_0123456789abcdefbm01_bigThumb.webp", Logical(Token3, 789)],
            ],
            table3LruNames: [Logical(table3Only, 999)]);

        var threeResult = ThumbnailCacheManifest.ParseAppliedTokens(threeBucketData);
        Assert.True(threeResult.Available);
        Assert.Null(threeResult.Error);
        Assert.Equal(3, threeResult.AppliedTokens.Count);
        Assert.Contains(Token, threeResult.AppliedTokens);
        Assert.Contains(Token2, threeResult.AppliedTokens);
        Assert.Contains(Token3, threeResult.AppliedTokens);
        Assert.DoesNotContain(table3Only, threeResult.AppliedTokens);
    }

    [Fact]
    public void MalformedOrTruncatedManifestsDegradeWithoutThrowing()
    {
        var valid = BuildManifest([Logical(Token)], [[Logical(Token)]]);

        var shortData = ThumbnailCacheManifest.ParseAppliedTokens(new byte[3]);
        Assert.False(shortData.Available);

        var badVersion = valid.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(badVersion, 3);
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(badVersion).Available);

        var truncated = valid.AsSpan(0, valid.Length - 8).ToArray();
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(truncated).Available);

        var noRegistry = valid.AsSpan(0, 8 + 4 + 1 + 16).ToArray(); // only header + 1 bogus partial first record
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(noRegistry).Available);

        var zeroBuckets = BuildManifest([], []);
        Assert.False(ThumbnailCacheManifest.ParseAppliedTokens(zeroBuckets).Available);
    }

    [Fact]
    public void EmptyRegistryIsUnavailableNotUnapplied()
    {
        var result = ThumbnailCacheManifest.ParseAppliedTokens(BuildManifest([], [[]]));
        Assert.False(result.Available);
        Assert.Empty(result.AppliedTokens);
    }

    [Fact]
    public void BmOnlyRegistryIsAvailableWithZeroTokens()
    {
        var result = ThumbnailCacheManifest.ParseAppliedTokens(
            BuildManifest([], [["123_0123456789abcdefbm12_bigThumb.webp"]]));
        Assert.True(result.Available);
        Assert.Null(result.Error);
        Assert.Empty(result.AppliedTokens);
    }

    [Fact]
    public void LoadAppliedFiltersByTargetAccountXuid()
    {
        const ulong xuidA = 2535452395643360UL;
        const ulong xuidB = 2535430107670612UL;

        var ms = new MemoryStream();
        void U32(uint v) => ms.Write(BitConverter.GetBytes(v));
        void Name(string s)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            U32((uint)bytes.Length);
            ms.Write(bytes);
        }

        U32(2); U32(0); // 空表 1
        U32(2);         // 2 个账号分桶
        ms.Write(BitConverter.GetBytes(xuidA)); U32(1); Name(Logical(Token));
        ms.Write(BitConverter.GetBytes(xuidB)); U32(1); Name(Logical(Token2, 456));

        var path = Path.Combine(Path.GetTempPath(), $"fh6manifest_{Guid.NewGuid():N}.manifest");
        try
        {
            File.WriteAllBytes(path, ms.ToArray());

            // 模拟游戏进程持有共享读写锁打开 .manifest
            using var gameLock = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            var result = ThumbnailCacheManifest.LoadApplied(path, xuidB.ToString());

            Assert.True(result.Available, result.Error);
            Assert.Single(result.AppliedTokens);
            Assert.Contains(Token2, result.AppliedTokens);
            Assert.DoesNotContain(Token, result.AppliedTokens);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }
}
