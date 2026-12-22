using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

public interface IHudRenderer : IDisposable
{
    string Name { get; }

    SKSize DesignSize { get; }

    /// <summary>按 1x 设计坐标绘制，由调用方负责整体缩放。</summary>
    void Render(SKCanvas canvas, in HudFrame frame, float backdropOpacity);
}
