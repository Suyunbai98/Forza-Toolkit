using FH6Manager.App.Hud.Rendering;
using SkiaSharp;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class GForceTrailTests
{
    [Fact]
    public void TrailExpiresEvenWhenGForceValuesStayTheSame()
    {
        var renderer = new GForceRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(
            (int)GForceRenderer.DesignWidth, (int)GForceRenderer.DesignHeight,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);

        Assert.False(renderer.HasActiveGForceTrail);

        renderer.Render(canvas, 1f, 0f, 1f, 1f, "#34D399", trailEnabled: true, trailSeconds: 0.2, backdropOpacity: 0f);
        Assert.True(renderer.HasActiveGForceTrail);

        Thread.Sleep(400);

        // 相同的 G 值再次渲染：过期轨迹点被清理，队列自然变空
        renderer.Render(canvas, 1f, 0f, 1f, 1f, "#34D399", trailEnabled: true, trailSeconds: 0.2, backdropOpacity: 0f);
        Assert.False(renderer.HasActiveGForceTrail);

        // 关闭轨迹后不残留活动点
        renderer.Render(canvas, 0f, 0f, 0f, 0f, "#34D399", trailEnabled: true, trailSeconds: 0.2, backdropOpacity: 0f);
        Assert.True(renderer.HasActiveGForceTrail);
        renderer.Render(canvas, 0f, 0f, 0f, 0f, "#34D399", trailEnabled: false, trailSeconds: 0.2, backdropOpacity: 0f);
        Assert.False(renderer.HasActiveGForceTrail);
    }

    [Fact]
    public void ResetClearsActiveTrail()
    {
        var renderer = new GForceRenderer();
        using var bitmap = new SKBitmap(new SKImageInfo(
            (int)GForceRenderer.DesignWidth, (int)GForceRenderer.DesignHeight,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);

        renderer.Render(canvas, 0.5f, 0.5f, 0.7f, 0.7f, "#34D399", trailEnabled: true, trailSeconds: 1.0, backdropOpacity: 0f);
        Assert.True(renderer.HasActiveGForceTrail);
        renderer.ResetTrail();
        Assert.False(renderer.HasActiveGForceTrail);
    }
}
