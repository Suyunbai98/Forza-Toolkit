using FH6Manager.App.Hud;
using FH6Manager.App.Hud.Rendering;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class AeroCurveRendererTests
{
    private static HudFrame Frame(float speed, int rpm, float ratio, string gear, bool redline = false, bool blink = false, bool stale = false) =>
        new(speed, rpm, ratio, gear, 0.5f, 0.2f, 0, 0, 120f, "kW", 300f, 1.2f, true, "KM/H", redline, false, stale, blink, true, false);

    [Fact]
    public void Preset04IsDetachedFromFrontendAndRendererRemainsIntact()
    {
        Assert.DoesNotContain(HudPreset.All, p => p.Id == "aero-curve");
        Assert.Same(HudPreset.Default, HudPreset.Get("aero-curve"));
        Assert.Equal(3, HudPreset.All.Count);
        Assert.Equal(3, HudPreset.All.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        using var renderer = new AeroCurveRenderer();
        Assert.Equal("流光弧影", renderer.Name);
        Assert.Equal(580f, renderer.DesignSize.Width);
        Assert.Equal(136f, renderer.DesignSize.Height);
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(0.5f, false)]
    [InlineData(1.0f, false)]
    [InlineData(float.NaN, false)]
    [InlineData(1.5f, false)]
    [InlineData(0.5f, true)]
    public void RenderHandlesRatioAndStaleEdgesWithoutThrowing(float ratio, bool stale)
    {
        using var renderer = new AeroCurveRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(580, 136, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        renderer.Render(canvas, Frame(stale ? 0 : 190, stale ? 0 : 7800, ratio, stale ? "-" : "4", stale: stale), 0.5f);

        Assert.True(bitmap.GetPixel(300, 70).Alpha > 0);
    }

    [Fact]
    public void StaleFrameIsDimmedAndDisposeIsIdempotent()
    {
        using var normal = new SKBitmap(new SKImageInfo(580, 136, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(normal))
        using (var renderer = new AeroCurveRenderer())
            renderer.Render(canvas, Frame(190, 7800, 0.78f, "4"), 0.6f);

        using var stale = new SKBitmap(new SKImageInfo(580, 136, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(stale))
        using (var renderer = new AeroCurveRenderer())
            renderer.Render(canvas, Frame(0, 0, 0f, "-", stale: true), 0.6f);

        var normalAlpha = normal.GetPixel(300, 70).Alpha;
        var staleAlpha = stale.GetPixel(300, 70).Alpha;
        Assert.True(normalAlpha > 0);
        Assert.True(staleAlpha > 0);
        Assert.True(staleAlpha < normalAlpha);

        using var lastBitmap = new SKBitmap(new SKImageInfo(580, 136, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var lastCanvas = new SKCanvas(lastBitmap);
        var disposable = new AeroCurveRenderer();
        disposable.Render(lastCanvas, Frame(0, 0, 0, "N"), 0.5f);
        disposable.Dispose();
        disposable.Dispose();
    }

    [Fact]
    public void OuterGlowBleedsOutsideActiveSegmentsIncludingRedlineTopTip()
    {
        using var renderer = new AeroCurveRenderer();

        using var idle = new SKBitmap(new SKImageInfo(580, 136, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(idle))
            renderer.Render(canvas, Frame(0, 0, 0f, "N"), 0.5f);

        using var full = new SKBitmap(new SKImageInfo(580, 136, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(full))
            renderer.Render(canvas, Frame(1024, 9000, 1.0f, "6", redline: true), 0.5f);

        // 1) 直轨下方外发光区（StraightBottomY = 116，取 y = 122 处于底槽之外）
        var idleBelow = idle.GetPixel(220, 122);
        var fullBelow = full.GetPixel(220, 122);
        Assert.True(fullBelow.Alpha > idleBelow.Alpha || fullBelow.Blue > idleBelow.Blue,
            $"直轨外发光未溢出: idle={idleBelow}, full={fullBelow}");

        // 2) 红线弧轨顶端上方外发光区（a1=10° 时顶端约在 (540, 60)，取 (540, 52) 处于弧格之外）
        var idleTop = idle.GetPixel(540, 52);
        var fullTop = full.GetPixel(540, 52);
        Assert.True(fullTop.Red > idleTop.Red + 10,
            $"红线顶端外发光被裁剪: idle={idleTop}, full={fullTop}");
    }
}
