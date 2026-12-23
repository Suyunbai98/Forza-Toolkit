using FH6Manager.App.Hud;
using FH6Manager.App.Hud.Rendering;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class RendererCacheTests
{
    private static HudFrame Frame() => new(
        123, 5000, 0.62f, "3",
        0.5f, 0.2f, 0f, 0f,
        120f, "kW", 300f, 1.2f,
        true, "KM/H", false, false, false, false, true, true);

    [Fact]
    public void F1AndDetailedStaticLayersRenderAndRebuild()
    {
        using var f1 = new F1ClassicRenderer();
        using var detailed = new DetailedInfoRenderer();

        using var b1 = new SKBitmap(new SKImageInfo(520, 520, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var c1 = new SKCanvas(b1);
        f1.Render(c1, Frame(), 0.5f);
        f1.Render(c1, Frame(), 0.5f);     // 命中静态缓存
        f1.Render(c1, Frame(), 0.2f);     // 透明度变化 → 重建
        Assert.True(b1.GetPixel(260, 260).Alpha > 0);

        using var b2 = new SKBitmap(new SKImageInfo(580, 210, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var c2 = new SKCanvas(b2);
        detailed.Render(c2, Frame(), 0.5f);
        detailed.Render(c2, Frame(), 0.5f);
        detailed.Render(c2, Frame(), 0.1f);
        Assert.True(b2.GetPixel(290, 105).Alpha > 0);
    }

    [Fact]
    public void GForceStaticLayerAndTrailRenderRepeatedly()
    {
        using var g = new GForceRenderer();
        using var bmp = new SKBitmap(new SKImageInfo(220, 290, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);

        g.Render(canvas, 0.5f, 0.2f, 0.54f, 0.8f, "#34D399", true, 0.8, 0.5f);
        g.Render(canvas, 0.5f, 0.2f, 0.54f, 0.8f, "#34D399", true, 0.8, 0.5f);
        g.Render(canvas, -0.3f, 0.4f, 0.5f, 0.9f, "#34D399", true, 0.8, 0.2f);

        Assert.True(g.HasActiveGForceTrail);
        Assert.True(bmp.GetPixel(110, 110).Alpha > 0);
    }
}
