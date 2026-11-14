using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

public interface IHudRenderer
{
    string Name { get; }

    /// <summary>按 1x 设计坐标绘制（450×140），由调用方负责整体缩放。</summary>
    void Render(SKCanvas canvas, in HudFrame frame);
}
