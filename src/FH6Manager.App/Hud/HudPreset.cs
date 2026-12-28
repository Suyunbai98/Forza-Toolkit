using FH6Manager.App.Hud.Rendering;
using SkiaSharp;

namespace FH6Manager.App.Hud;

public sealed record HudPreset(string Id, string Name, string Description, IHudRenderer Renderer)
{
    public SKSize DesignSize => Renderer.DesignSize;

    public static IReadOnlyList<HudPreset> All { get; } =
    [
        new HudPreset("racing-classic", "竞速经典", "Racing Strip · 速度 · 挡位 · 转速 · 踏板",
            new RacingStripRenderer()),
        new HudPreset("detailed-info", "详实信息", "功率 · 扭矩 · 增压 · 踏板",
            new DetailedInfoRenderer()),
        new HudPreset("f1-classic", "现代F1", "圆形仪表 · 速度 · 转速 · 挡位 · 踏板",
            new F1ClassicRenderer()),
        new HudPreset("aero-curve", "流光弧影", "超透弧翼 · 速度 · 挡位 · 38 格自适应转速",
            new AeroCurveRenderer()),
    ];

    public static HudPreset Default => All[0];

    public static HudPreset Get(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Default;

    private static bool _disposed;

    /// <summary>应用退出时统一释放全局预设渲染器（与局部的 HudFrameRenderer.Dispose 解耦）。</summary>
    public static void DisposeAll()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var preset in All)
            preset.Renderer.Dispose();
    }
}
