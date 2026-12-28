using FH6Manager.App.Hud;
using FH6Manager.App.Hud.Rendering;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class AeroCurveRendererTests
{
    private const int Width = (int)AeroCurveRenderer.DesignWidth;
    private const int Height = (int)AeroCurveRenderer.DesignHeight;

    private static HudFrame Frame(float speed, int rpm, float ratio, string gear, bool redline = false, bool blink = false, bool stale = false) =>
        new(speed, rpm, ratio, gear, 0.5f, 0.2f, 0, 0, 120f, "kW", 300f, 1.2f, true, "KM/H", redline, false, stale, blink, true, false);

    private static SKBitmap RenderFrame(AeroCurveRenderer renderer, in HudFrame frame, float backdropOpacity = 0.78f)
    {
        var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        renderer.Render(canvas, frame, backdropOpacity);
        return bitmap;
    }

    [Fact]
    public void Preset04IsRegisteredWithExpectedMetadata()
    {
        Assert.Equal(4, HudPreset.All.Count);
        Assert.Equal(4, HudPreset.All.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(HudPreset.All, p => p.Id == "aero-curve");

        var preset = HudPreset.Get("aero-curve");
        Assert.Equal("aero-curve", preset.Id);
        Assert.Equal("流光弧影", preset.Name);
        Assert.Equal(620f, preset.DesignSize.Width);
        Assert.Equal(124f, preset.DesignSize.Height);

        var settings = new HudSettings();
        Assert.Equal(0.78, settings.For("aero-curve").BackdropOpacity, 3);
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
        using var bitmap = RenderFrame(renderer, Frame(stale ? 0 : 190, stale ? 0 : 7800, ratio, stale ? "-" : "4", stale: stale), 0.78f);

        // 主读数下方电光蓝激光线中心在任何状态下均应可见
        Assert.True(bitmap.GetPixel(280, 65).Alpha > 0);
    }

    [Fact]
    public void StaleFrameIsDimmedAndDisposeIsIdempotent()
    {
        using var renderer = new AeroCurveRenderer();
        using var normal = RenderFrame(renderer, Frame(190, 7800, 0.78f, "4"), 0.78f);
        using var stale = RenderFrame(renderer, Frame(0, 0, 0f, "-", stale: true), 0.78f);

        // 激光线像素在 Stale 状态下整体经 SaveLayer alpha(140) 降暗
        var normalAlpha = normal.GetPixel(280, 65).Alpha;
        var staleAlpha = stale.GetPixel(280, 65).Alpha;
        Assert.True(normalAlpha > 0);
        Assert.True(staleAlpha > 0);
        Assert.True(staleAlpha < normalAlpha);

        using var lastBitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var lastCanvas = new SKCanvas(lastBitmap);
        var disposable = new AeroCurveRenderer();
        disposable.Render(lastCanvas, Frame(0, 0, 0, "N"), 0.78f);
        disposable.Dispose();
        disposable.Dispose();
    }

    [Fact]
    public void SpeedAbove999ClampsTo999()
    {
        using var renderer = new AeroCurveRenderer();
        using var at999 = RenderFrame(renderer, Frame(999, 7800, 0.85f, "6"), 0.78f);
        using var at1050 = RenderFrame(renderer, Frame(1050, 7800, 0.85f, "6"), 0.78f);

        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            Assert.Equal(at999.GetPixel(x, y), at1050.GetPixel(x, y));
        }
    }

    [Fact]
    public void RpmTrackIsAdaptiveAndShadowsCutOffAtBar31()
    {
        using var renderer = new AeroCurveRenderer();

        // 1) 100% 自适应：相同 RpmRatio 下，原始 frame.Rpm 不同（3200 vs 9500）时转速轨像素完全一致
        using var lowRawRpm = RenderFrame(renderer, Frame(120, 3200, 0.5f, "3"), 0.78f);
        using var highRawRpm = RenderFrame(renderer, Frame(120, 9500, 0.5f, "3"), 0.78f);
        for (var y = 80; y < Height; y++)
        for (var x = 0; x < Width; x++)
            Assert.Equal(lowRawRpm.GetPixel(x, y), highRawRpm.GetPixel(x, y));
        for (var y = 30; y < 80; y++)
        for (var x = 420; x < Width; x++)
            Assert.Equal(lowRawRpm.GetPixel(x, y), highRawRpm.GetPixel(x, y));

        // 2) 随 ratio 渐进点亮：0 -> 0.5 -> 1.0
        using var idle = RenderFrame(renderer, Frame(0, 0, 0f, "N"), 0.78f);
        using var half = RenderFrame(renderer, Frame(150, 4500, 0.5f, "3"), 0.78f);
        using var full = RenderFrame(renderer, Frame(290, 8800, 1.0f, "6", redline: true), 0.78f);

        // #10 (i=9) 直轨中段：half 与 full 均点亮，idle 未点亮
        var idleBar10 = idle.GetPixel(227, 90);
        var halfBar10 = half.GetPixel(227, 90);
        Assert.True(halfBar10.Blue > idleBar10.Blue + 60, $"#10 在 ratio=0.5 时应点亮: idle={idleBar10}, half={halfBar10}");

        // #24 (i=23) 直轨后段：half 未点亮，full 点亮
        var idleBar24 = idle.GetPixel(383, 90);
        var halfBar24 = half.GetPixel(383, 90);
        var fullBar24 = full.GetPixel(383, 90);
        Assert.Equal(idleBar24, halfBar24);
        Assert.True(fullBar24.Green > idleBar24.Green + 60, $"#24 在 ratio=1.0 时应点亮: idle={idleBar24}, full={fullBar24}");

        // #32..#38 尾翼红线区：half 未点亮，full 点亮鲜红
        var maxRedDeltaHalf = 0;
        var maxRedDeltaFull = 0;
        for (var y = 35; y <= 52; y++)
        for (var x = 535; x <= 598; x++)
        {
            var iPx = idle.GetPixel(x, y);
            var hPx = half.GetPixel(x, y);
            var fPx = full.GetPixel(x, y);
            maxRedDeltaHalf = Math.Max(maxRedDeltaHalf, hPx.Red - iPx.Red);
            maxRedDeltaFull = Math.Max(maxRedDeltaFull, fPx.Red - iPx.Red);
        }

        Assert.Equal(0, maxRedDeltaHalf);
        Assert.True(maxRedDeltaFull > 60, $"红线尾翼在 ratio=1.0 时应点亮鲜红，实际 delta={maxRedDeltaFull}");

        // 3) 静态下延阴影（#1 下方 y=98）与 #1..#27 微光
        Assert.True(idle.GetPixel(123, 98).Alpha > 0, "#1 静态 2.5D 下延投影应存在");

        var straightGlowFound = false;
        for (var y = 96; y <= 100 && !straightGlowFound; y++)
        for (var x = 164; x <= 176 && !straightGlowFound; x++)
        {
            var iPx = idle.GetPixel(x, y);
            var hPx = half.GetPixel(x, y);
            if (hPx.Blue > iPx.Blue || hPx.Alpha > iPx.Alpha)
                straightGlowFound = true;
        }

        Assert.True(straightGlowFound, "直轨 #1..#27 点亮时应在条外产生克制微光");

        // 4) #32..#38 红线尾翼严格零外溢光晕/阴影（条外上方与外侧像素与 idle 完全一致）
        for (var y = 24; y <= 31; y++)
        for (var x = 535; x <= 600; x++)
            Assert.Equal(idle.GetPixel(x, y), full.GetPixel(x, y));

        for (var y = 34; y <= 58; y++)
        for (var x = 612; x < Width; x++)
            Assert.Equal(idle.GetPixel(x, y), full.GetPixel(x, y));
    }
}
