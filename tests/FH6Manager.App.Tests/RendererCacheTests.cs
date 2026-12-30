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

        using var aero = new AeroCurveRenderer();
        using var b3 = new SKBitmap(new SKImageInfo(620, 124, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var c3 = new SKCanvas(b3);
        aero.Render(c3, Frame(), 0.78f);
        aero.Render(c3, Frame(), 0.78f);   // 命中静态缓存
        aero.Render(c3, Frame(), 0.2f);    // 透明度变化 → 重建
        Assert.True(b3.GetPixel(280, 65).Alpha > 0);
    }

    [Fact]
    public void F1CurvedLabelsStayAboveProgressArcs()
    {
        using var f1 = new F1ClassicRenderer();

        SKBitmap RenderWith(float throttle, float brake)
        {
            var bmp = new SKBitmap(new SKImageInfo(520, 520, SKColorType.Bgra8888, SKAlphaType.Premul));
            using var canvas = new SKCanvas(bmp);
            f1.Render(canvas, Frame() with { Throttle = throttle, Brake = brake }, 0.5f);
            return bmp;
        }

        using var idle = RenderWith(0f, 0f);
        using var full = RenderWith(1f, 1f);
        var textColor = SKColor.Parse("#F2F5FA");

        // 满油门/满刹车时，THROTTLE/BRAKE 字形核心像素仍必须是文字色（而不是被绿/红弧覆盖）。
        var checkedPixels = 0;
        for (var y = 0; y < 520; y++)
        for (var x = 0; x < 520; x++)
        {
            var dx = x - 260f;
            var dy = y - 260f;
            var r = MathF.Sqrt(dx * dx + dy * dy);
            if (r < 165f || r > 200f || idle.GetPixel(x, y) != textColor) continue;
            checkedPixels++;
            Assert.Equal(textColor, full.GetPixel(x, y));
        }

        Assert.True(checkedPixels > 20, $"应检测到弧形文字核心像素，实际 {checkedPixels}");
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

    [Fact]
    public void TireInfoRendererPreservesThinBorderAcrossFrames()
    {
        using var renderer = new TireInfoRenderer();

        using var frame1 = new SKBitmap(new SKImageInfo(220, 230, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(frame1))
        {
            canvas.Clear(SKColors.Transparent);
            renderer.Render(canvas, 82, 86, 74, 105, 0.42f, 0.42f, 0.39f, 0.39f, "C", 0.5f);
        }

        using var frame2 = new SKBitmap(new SKImageInfo(220, 230, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(frame2))
        {
            canvas.Clear(SKColors.Transparent);
            renderer.Render(canvas, 82, 86, 74, 105, 0.42f, 0.42f, 0.39f, 0.39f, "C", 0.5f);
        }

        // 中心背景区域像素在第 1 帧与第 2 帧必须完全一致（不得被 _stroke=Fill 白雾覆盖）
        Assert.Equal(frame1.GetPixel(110, 115), frame2.GetPixel(110, 115));
        Assert.Equal(frame1.GetPixel(100, 115), frame2.GetPixel(100, 115));
        Assert.Equal(frame1.GetPixel(110, 5), frame2.GetPixel(110, 5));
    }

    [Fact]
    public void AeroCurveRendererRepeatedStaticLayerRebuildSucceeds100Times()
    {
        using var aero = new AeroCurveRenderer();
        using var bmp = new SKBitmap(new SKImageInfo(620, 124, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bmp);

        for (var i = 0; i < 100; i++)
        {
            var opacity = 0.1f + (i % 10) * 0.09f;
            canvas.Save();
            var scale = 0.8f + (i % 3) * 0.2f;
            canvas.Scale(scale, scale);
            aero.Render(canvas, Frame(), opacity);
            canvas.Restore();
        }

        Assert.True(bmp.GetPixel(280, 65).Alpha > 0);
    }
}