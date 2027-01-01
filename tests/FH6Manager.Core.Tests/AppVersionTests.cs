using FH6Manager.Core.Updates;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("v1.0.9", "V1.0.9")]
    [InlineData("1.0.9+abc123", "1.0.9")]
    [InlineData("1.0.9+build.456", "v1.0.9.0")]
    [InlineData("v1.0", "1.0.0")]
    [InlineData("1.2.3.0", "1.2.3")]
    public void EqualVersionsCompareEqual(string a, string b)
    {
        var va = AppVersion.Parse(a);
        var vb = AppVersion.Parse(b);
        Assert.Equal(va, vb);
        Assert.True(va == vb);
        Assert.Equal(va.GetHashCode(), vb.GetHashCode());
        Assert.Equal(0, va.CompareTo(vb));
    }

    [Theory]
    [InlineData("1.0.9", "1.0.10")]
    [InlineData("1.0.9", "1.0.9.1")]
    [InlineData("1.0", "1.0.1")]
    [InlineData("1.1.0-beta.1", "1.1.0")]
    [InlineData("1.1.0-beta.2", "1.1.0-beta.10")]
    [InlineData("1.1.0-alpha.1", "1.1.0-alpha.beta")]
    [InlineData("1.1.0-alpha", "1.1.0-beta")]
    [InlineData("1.1.0-1", "1.1.0-alpha")]
    public void VersionOrderingFollowsSemVer(string smaller, string larger)
    {
        var vs = AppVersion.Parse(smaller);
        var vl = AppVersion.Parse(larger);
        Assert.True(vs < vl, $"{vs} should be < {vl}");
        Assert.True(vl > vs, $"{vl} should be > {vs}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("1")]
    [InlineData("1.2.3.4.5")]
    [InlineData("1.2.a")]
    [InlineData("1.-2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-beta..1")]
    [InlineData("1.2.3-01")]
    [InlineData("1.2.3+build..1")]
    [InlineData("1.2.3+bad_char")]
    [InlineData("1..3")]
    public void InvalidStringsReturnFalse(string? raw)
    {
        Assert.False(AppVersion.TryParse(raw, out _));
    }

    [Fact]
    public void ToStringAndDisplayStringFormatCorrectly()
    {
        Assert.Equal("1.0.9", AppVersion.Parse("v1.0.9+deadbeef").ToString());
        Assert.Equal("V1.0.9", AppVersion.Parse("1.0.9").ToDisplayString());
        Assert.Equal("1.0.9.2", AppVersion.Parse("1.0.9.2").ToString());
        Assert.Equal("V1.2.0-rc.1", AppVersion.Parse("v1.2.0-rc.1+sha").ToDisplayString());
    }
}
