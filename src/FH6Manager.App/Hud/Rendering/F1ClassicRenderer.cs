using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>预设 03 · F1经典（520×520，圆形仪表）。</summary>
public sealed class F1ClassicRenderer : IHudRenderer
{
    private const float DesignWidth = 520f;
    private const float DesignHeight = 520f;
    private const float CenterX = 260f;
    private const float CenterY = 260f;

    private const float StartAngle = 135f;
    private const float SweepAngle = 270f;

    private const float SpeedRadius = 225f;
    private const float ThrottleRadius = 183f;
    private const float BrakeRadius = 143f;

    private static readonly SKColor Text = SKColor.Parse("#F2F5FA");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Blue = SKColor.Parse("#2E6BFF");
    private static readonly SKColor Green = SKColor.Parse("#22C55E");
    private static readonly SKColor Red = SKColor.Parse("#FF4D4F");
    private static readonly SKColor Track = SKColor.Parse("#1B2130");
    private static readonly SKColor Panel = SKColor.Parse("#0A0D14");

    private readonly SKPaint _arc = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    public string Name => "F1经典";

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Render(SKCanvas canvas, in HudFrame frame, float backdropOpacity)
    {
        using var labelFont = new SKFont(HudFonts.Medium, 11f);
        using var unitFont = new SKFont(HudFonts.Medium, 14f);
        using var smallFont = new SKFont(HudFonts.Medium, 12f);
        using var arcLabelFont = new SKFont(HudFonts.Bold, 16f);
        using var speedFont = new SKFont(HudFonts.Stencil, 94f);
        using var rpmFont = new SKFont(HudFonts.Stencil, 44f);
        using var gearFont = new SKFont(HudFonts.Stencil, 42f);
        using var gearLabelFont = new SKFont(HudFonts.Medium, 14f);
        using var drsFont = new SKFont(HudFonts.Bold, 16f);

        DrawPanel(canvas, backdropOpacity);

        var mph = frame.SpeedUnit.Equals("MPH", StringComparison.OrdinalIgnoreCase);
        var maxSpeed = mph ? 220f : 350f;
        var speedRatio = Math.Clamp(frame.SpeedKmh / maxSpeed, 0f, 1f);

        // 外圈：速度
        DrawRing(canvas, SpeedRadius, 30f, StartAngle, SweepAngle, Track);
        DrawRing(canvas, SpeedRadius, 30f, StartAngle, SweepAngle * speedRatio, Blue);
        DrawSpeedLabels(canvas, labelFont, mph, speedRatio);

        // 内圈：油门
        DrawRing(canvas, ThrottleRadius, 24f, StartAngle, SweepAngle, Track);
        DrawRing(canvas, ThrottleRadius, 24f, StartAngle, SweepAngle * Math.Clamp(frame.Throttle, 0f, 1f), Green);

        // 刹车
        DrawRing(canvas, BrakeRadius, 18f, StartAngle, SweepAngle, Track);
        if (frame.Brake > 0.01f)
            DrawRing(canvas, BrakeRadius, 18f, StartAngle, SweepAngle * Math.Clamp(frame.Brake, 0f, 1f), Red);

        DrawArcLabel(canvas, "THROTTLE", ThrottleRadius + 2f, StartAngle + SweepAngle * 0.34f, arcLabelFont, Text);
        DrawArcLabel(canvas, "BRAKE", BrakeRadius, 15f, arcLabelFont, Text);

        // 中央数据
        DrawCentered(canvas, MathF.Round(frame.SpeedKmh).ToString("0"), speedFont, CenterX, 238, Text);
        DrawCentered(canvas, frame.SpeedUnit, unitFont, CenterX, 262, Muted);
        DrawCentered(canvas, frame.Rpm.ToString("0"), rpmFont, CenterX, 326, Text);
        DrawCentered(canvas, "RPM", smallFont, CenterX, 346, Muted);

        DrawDrs(canvas, drsFont);

        // 档位
        var gearText = frame.Gear;
        var gearWidth = gearFont.MeasureText(gearText);
        var labelWidth = gearLabelFont.MeasureText("GEAR");
        var totalWidth = labelWidth + 12 + gearWidth;
        var startX = CenterX - totalWidth / 2f;
        _text.Color = Muted;
        canvas.DrawText("GEAR", startX, 462 - gearLabelFont.Metrics.Ascent, gearLabelFont, _text);
        _text.Color = Text;
        canvas.DrawText(gearText, startX + labelWidth + 12, 462 - gearFont.Metrics.Ascent, gearFont, _text);
    }

    private void DrawPanel(SKCanvas canvas, float backdropOpacity)
    {
        var alpha = (byte)Math.Clamp((0.65f + 0.35f * backdropOpacity) * 255f, 0f, 255f);
        _fill.Color = new SKColor(Panel.Red, Panel.Green, Panel.Blue, alpha);
        canvas.DrawRoundRect(new SKRect(0, 0, DesignWidth, DesignHeight), 26, 26, _fill);

        _arc.Style = SKPaintStyle.Stroke;
        _arc.StrokeWidth = 1f;
        _arc.Color = new SKColor(255, 255, 255, 16);
        canvas.DrawRoundRect(new SKRect(0.5f, 0.5f, DesignWidth - 0.5f, DesignHeight - 0.5f), 26, 26, _arc);
        _arc.Style = SKPaintStyle.Stroke;
    }

    private void DrawRing(SKCanvas canvas, float radius, float thickness, float start, float sweep, SKColor color)
    {
        if (MathF.Abs(sweep) < 0.1f) return;

        _arc.StrokeWidth = thickness;
        _arc.Color = color;
        var rect = new SKRect(CenterX - radius, CenterY - radius, CenterX + radius, CenterY + radius);
        canvas.DrawArc(rect, start, sweep, false, _arc);
    }

    private void DrawSpeedLabels(SKCanvas canvas, SKFont font, bool mph, float ratio)
    {
        var max = mph ? 220 : 350;
        var labels = mph
            ? new[] { 0, 40, 80, 120, 160, 200, 220 }
            : new[] { 0, 60, 120, 180, 240, 300, 350 };

        foreach (var value in labels)
        {
            var angle = StartAngle + SweepAngle * (value / (float)max);
            var rad = angle * MathF.PI / 180f;
            var x = CenterX + (SpeedRadius + 16) * MathF.Cos(rad);
            var y = CenterY + (SpeedRadius + 16) * MathF.Sin(rad);

            canvas.Save();
            canvas.Translate(x, y);
            canvas.RotateDegrees(angle + 90);
            var text = value.ToString();
            _text.Color = value / (float)max <= ratio ? new SKColor(220, 228, 245) : new SKColor(110, 120, 140);
            var width = font.MeasureText(text);
            canvas.DrawText(text, -width / 2, font.Metrics.CapHeight / 2, font, _text);
            canvas.Restore();
        }
    }

    private void DrawArcLabel(SKCanvas canvas, string text, float radius, float angle, SKFont font, SKColor color)
    {
        var rad = angle * MathF.PI / 180f;
        var x = CenterX + radius * MathF.Cos(rad);
        var y = CenterY + radius * MathF.Sin(rad);

        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(angle + 90);
        _text.Color = color;
        var width = font.MeasureText(text);
        canvas.DrawText(text, -width / 2, 5, font, _text);
        canvas.Restore();
    }

    private void DrawCentered(SKCanvas canvas, string text, SKFont font, float x, float baseline, SKColor color)
    {
        _text.Color = color;
        var width = font.MeasureText(text);
        canvas.DrawText(text, x - width / 2, baseline, font, _text);
    }

    private void DrawDrs(SKCanvas canvas, SKFont font)
    {
        const float width = 84f;
        const float height = 26f;
        var left = CenterX - width / 2;
        var top = 368f;

        _fill.Color = new SKColor(16, 20, 30, 255);
        canvas.DrawRoundRect(new SKRect(left, top, left + width, top + height), 6, 6, _fill);

        _arc.StrokeWidth = 1f;
        _arc.Color = new SKColor(255, 255, 255, 40);
        canvas.DrawRoundRect(new SKRect(left, top, left + width, top + height), 6, 6, _arc);

        _text.Color = Text;
        var textWidth = font.MeasureText("DRS");
        canvas.DrawText("DRS", CenterX - textWidth / 2, top + height / 2 + 5, font, _text);
    }
}
