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
    public void RegisteredAsPreset04WithExpectedIdNameAndSize()
    {
        var preset = Assert.Single(HudPreset.All, p => p.Id == "aero-curve");
        Assert.Equal("流光弧影", preset.Name);
        Assert.Same(preset, HudPreset.Get("aero-curve"));
        Assert.Equal(580f, preset.DesignSize.Width);
        Assert.Equal(136f, preset.DesignSize.Height);
        Assert.Equal(4, HudPreset.All.Count);
        Assert.Equal(4, HudPreset.All.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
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
}
