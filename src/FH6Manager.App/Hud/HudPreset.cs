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
    ];

    public static HudPreset Default => All[0];

    public static HudPreset Get(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Default;
}
