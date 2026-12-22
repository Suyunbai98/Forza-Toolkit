using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>副 HUD · 四轮信息（220×230，2×2 胎温 + 打滑百分比）。</summary>
public sealed class TireInfoRenderer : IDisposable
{
    public const float DesignWidth = 220f;
    public const float DesignHeight = 230f;

    private static readonly SKColor Text = SKColor.Parse("#F2F5FA");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Dim = SKColor.Parse("#5A6274");
    private static readonly SKColor Tire = SKColor.Parse("#3BA7FF");
    private static readonly SKColor TireEdge = SKColor.Parse("#8FD0FF");
    private static readonly SKColor Bar = SKColor.Parse("#22D3EE");
    private static readonly SKColor Track = SKColor.Parse("#2A3140");

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };

    private readonly SKTypeface _labelTypeface = SKTypeface.FromFamilyName("Microsoft YaHei UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
    private readonly SKFont _labelFont;
    private readonly SKFont _tempFont = new(HudFonts.SemiBold, 23f);
    private readonly SKFont _unitFont = new(HudFonts.Medium, 10f);
    private readonly SKFont _percentFont = new(HudFonts.SemiBold, 14f);

    public TireInfoRenderer() => _labelFont = new SKFont(_labelTypeface, 11f);

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Dispose()
    {
        _fill.Dispose();
        _stroke.Dispose();
        _textPaint.Dispose();
        _labelFont.Dispose();
        _tempFont.Dispose();
        _unitFont.Dispose();
        _percentFont.Dispose();
        _labelTypeface.Dispose();
    }

    public void Render(SKCanvas canvas, float fl, float fr, float rl, float rr,
        float slipFl, float slipFr, float slipRl, float slipRr, string unit, float backdropOpacity)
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

        var useF = unit.Equals("F", StringComparison.OrdinalIgnoreCase);
        var unitText = useF ? "°F" : "°C";

        DrawCell(canvas, 0, 0, true, fl, slipFl, unitText);
        DrawCell(canvas, 110, 0, false, fr, slipFr, unitText);
        DrawCell(canvas, 0, 115, true, rl, slipRl, unitText);
        DrawCell(canvas, 110, 115, false, rr, slipRr, unitText);
    }

    private void DrawCell(SKCanvas canvas, float x0, float y0, bool leftTire, float temp, float slip, string unit)
    {
        DrawText(canvas, "胎温", x0 + 12, y0 + 18, _labelFont, Muted);

        var tempText = MathF.Round(temp).ToString("0");
        DrawText(canvas, tempText, x0 + 40, y0 + 32, _tempFont, Text);
        var width = _tempFont.MeasureText(tempText);
        DrawText(canvas, unit, x0 + 44 + width, y0 + 30, _unitFont, Dim);

        var tireX = leftTire ? x0 + 12 : x0 + 60;
        var tireY = y0 + 40;
        DrawTire(canvas, tireX, tireY, 38, 62);

        var barX = leftTire ? x0 + 58 : x0 + 34;
        var barY = tireY + 5;
        const float barW = 10f;
        const float barH = 52f;
        var ratio = Math.Clamp(MathF.Abs(slip), 0f, 1f);

        _fill.Color = Track;
        canvas.DrawRoundRect(new SKRect(barX, barY, barX + barW, barY + barH), 5, 5, _fill);

        var fillH = barH * ratio;
        _fill.Color = Bar;
        canvas.DrawRoundRect(new SKRect(barX, barY + barH - fillH, barX + barW, barY + barH), 5, 5, _fill);

        var pct = $"{ratio * 100:0}%";
        if (leftTire)
            DrawText(canvas, pct, x0 + 74, barY + 34, _percentFont, Muted);
        else
        {
            var w = _percentFont.MeasureText(pct);
            DrawText(canvas, pct, x0 + 28 - w, barY + 34, _percentFont, Muted);
        }
    }

    private void DrawTire(SKCanvas canvas, float x, float y, float w, float h)
    {
        _fill.Color = Tire;
        canvas.DrawRoundRect(new SKRect(x, y, x + w, y + h), 9, 9, _fill);

        _stroke.Style = SKPaintStyle.Stroke;
        _stroke.StrokeWidth = 1.2f;
        _stroke.Color = TireEdge.WithAlpha(120);
        canvas.DrawRoundRect(new SKRect(x + 1, y + 1, x + w - 1, y + h - 1), 8, 8, _stroke);

        _stroke.StrokeWidth = 1f;
        _stroke.Color = new SKColor(10, 30, 50, 70);
        for (var i = 1; i < 7; i++)
        {
            var yy = y + i * (h / 7f);
            canvas.DrawLine(x + 5, yy, x + w - 5, yy, _stroke);
        }

        _stroke.Style = SKPaintStyle.Fill;
    }

    private void DrawText(SKCanvas canvas, string text, float x, float baseline, SKFont font, SKColor color)
    {
        _textPaint.Color = color;
        canvas.DrawText(text, x, baseline, font, _textPaint);
    }

    private readonly SKPaint _textPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
}
