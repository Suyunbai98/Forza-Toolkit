using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>副 HUD · 悬挂信息（190×160，2×2 竖条）。</summary>
public sealed class SuspensionRenderer : IDisposable
{
    public const float DesignWidth = 190f;
    public const float DesignHeight = 160f;

    private static readonly SKColor Text = SKColor.Parse("#F2F5FA");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Bar = SKColor.Parse("#22D3EE");
    private static readonly SKColor Track = SKColor.Parse("#2A3140");

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _textPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly SKFont _labelFont = new(HudFonts.Medium, 11f);
    private readonly SKFont _percentFont = new(HudFonts.SemiBold, 17f);

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Dispose()
    {
        _fill.Dispose();
        _stroke.Dispose();
        _textPaint.Dispose();
        _labelFont.Dispose();
        _percentFont.Dispose();
    }

    public void Render(SKCanvas canvas, float fl, float fr, float rl, float rr, float backdropOpacity)
    {
        var alpha = (byte)Math.Clamp(backdropOpacity * 255f, 0f, 255f);
        if (alpha > 2)
        {
            _fill.Color = new SKColor(7, 9, 14, alpha);
            canvas.DrawRoundRect(new SKRect(0, 0, DesignWidth, DesignHeight), 14, 14, _fill);
            _stroke.Color = new SKColor(255, 255, 255, 22);
            _stroke.StrokeWidth = 1f;
            canvas.DrawRoundRect(new SKRect(0.5f, 0.5f, DesignWidth - 0.5f, DesignHeight - 0.5f), 14, 14, _stroke);
        }

        DrawCell(canvas, 0, 0, true, "FL", fl);
        DrawCell(canvas, 95, 0, false, "FR", fr);
        DrawCell(canvas, 0, 80, true, "RL", rl);
        DrawCell(canvas, 95, 80, false, "RR", rr);
    }

    private void DrawCell(SKCanvas canvas, float x0, float y0, bool leftBar, string label, float value)
    {
        var ratio = Math.Clamp(value, 0f, 1f);

        var barX = leftBar ? x0 + 16 : x0 + 95 - 24;

        _textPaint.Color = Muted;
        canvas.DrawText(label, barX, y0 + 20, _labelFont, _textPaint);
        const float barY = 26f;
        const float barW = 8f;
        const float barH = 42f;

        _fill.Color = Track;
        canvas.DrawRoundRect(new SKRect(barX, y0 + barY, barX + barW, y0 + barY + barH), 4, 4, _fill);

        var fillH = barH * ratio;
        _fill.Color = Bar;
        canvas.DrawRoundRect(new SKRect(barX, y0 + barY + barH - fillH, barX + barW, y0 + barY + barH), 4, 4, _fill);

        var text = $"{ratio * 100:0}%";
        if (leftBar)
        {
            _textPaint.Color = Text;
            canvas.DrawText(text, x0 + 32, y0 + 58, _percentFont, _textPaint);
        }
        else
        {
            var width = _percentFont.MeasureText(text);
            _textPaint.Color = Text;
            canvas.DrawText(text, x0 + 95 - 24 - 8 - width, y0 + 58, _percentFont, _textPaint);
        }
    }
}
