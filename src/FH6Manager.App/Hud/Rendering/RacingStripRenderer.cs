using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>预设 01 · Racing Strip（450×140，坐标见 docs/HUD-PRESET-01.md）。</summary>
public sealed class RacingStripRenderer : IHudRenderer
{
    private const float DesignWidth = 450f;
    private const float DesignHeight = 140f;

    private const float AxisX = 228f;
    private const float BarX0 = 100f;
    private const float BarX1 = 356f;
    private const int TickCount = 32;
    private const float TickGap = 3.2f;
    private const float TickHeight = 13f;
    private const float TickArc = 9f;

    private const float GearTop = 16f;
    private const float GearSize = 84f;
    private const float GearX = 8f;

    private const float NumberSize = 36f;
    private const float UnitSize = 12f;
    private const float SideGap = 14f;
    private const float GroupGap = 8f;

    private static readonly SKColor Text = SKColor.Parse("#E9EDF5");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Accent = SKColor.Parse("#E4002B");
    private static readonly SKColor AccentHigh = SKColor.Parse("#FF3450");
    private static readonly SKColor Track = SKColor.Parse("#3C4250");
    private static readonly SKColor Throttle = SKColor.Parse("#34D399");
    private static readonly SKColor BrakeColor = SKColor.Parse("#FF5A6E");
    private static readonly SKColor TickBright = SKColor.Parse("#F2F5FA");
    private static readonly SKColor PercentText = SKColor.Parse("#5A6374");

    private readonly SKPaint _paint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _textPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly SKFont _gearFont = new(HudFonts.Bold, GearSize);
    private readonly SKFont _numberFont = new(HudFonts.SemiBold, NumberSize);
    private readonly SKFont _unitFont = new(HudFonts.Medium, UnitSize);
    private readonly SKFont _labelFont = new(HudFonts.Medium, 11f);
    private readonly SKFont _percentFont = new(HudFonts.SemiBold, 13f);
    private readonly SKFont _smallFont = new(HudFonts.Medium, 9f);

    public string Name => "竞速经典";

    public void Dispose()
    {
        _paint.Dispose();
        _textPaint.Dispose();
        _gearFont.Dispose();
        _numberFont.Dispose();
        _unitFont.Dispose();
        _labelFont.Dispose();
        _percentFont.Dispose();
        _smallFont.Dispose();
    }

    public SKSize DesignSize => new(450, 140);

    public void Render(SKCanvas canvas, in HudFrame frame, float backdropOpacity)
    {
        var gearMetrics = _gearFont.Metrics;
        var gearHeight = gearMetrics.Descent - gearMetrics.Ascent;
        var gearCenter = GearTop + gearHeight / 2f;
        var gearBaseline = GearTop - gearMetrics.Ascent;

        _textPaint.Color = Text;
        canvas.DrawText(frame.Gear, GearX, gearBaseline, _gearFont, _textPaint);

        var barBaseY = gearCenter + 4f;
        var segWidth = (BarX1 - BarX0 - TickGap * (TickCount - 1)) / TickCount;
        var barCenter = (BarX0 + BarX1) / 2f;
        var filled = (int)MathF.Round(Math.Clamp(frame.RpmRatio, 0f, 1f) * TickCount);

        for (var i = 0; i < TickCount; i++)
        {
            var x = BarX0 + i * (segWidth + TickGap);
            var t = i / (float)(TickCount - 1);
            var arc = TickArc * (1f - MathF.Pow((x - barCenter) / (BarX1 - BarX0) * 2f, 2f));
            var top = barBaseY - arc - TickHeight;

            _paint.Color = i < filled
                ? (frame.Redline && frame.Blink && i >= filled - 6
                    ? AccentHigh
                    : Lerp(TickBright, Accent, i / (float)(TickCount - 1)))
                : Track;

            canvas.DrawRoundRect(new SKRect(x, top, x + segWidth, top + TickHeight), 1.5f, 1.5f, _paint);
        }

        var rowTop = barBaseY + 13f;
        DrawPair(canvas, _numberFont, _unitFont, rowTop, frame);

        DrawDivider(canvas, rowTop);
        DrawPedals(canvas, frame, _labelFont, _percentFont, _smallFont);
    }

    private static SKColor Lerp(SKColor from, SKColor to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new SKColor(
            (byte)(from.Red + (to.Red - from.Red) * t),
            (byte)(from.Green + (to.Green - from.Green) * t),
            (byte)(from.Blue + (to.Blue - from.Blue) * t));
    }

    private void DrawPair(SKCanvas canvas, SKFont numberFont, SKFont unitFont, float rowTop, in HudFrame frame)
    {
        var numberMetrics = numberFont.Metrics;
        var numberBaseline = rowTop - numberMetrics.Ascent;
        var unitBaseline = rowTop + 18f - unitFont.Metrics.Ascent;

        var rpmText = frame.Rpm.ToString("N0");
        var speedText = MathF.Round(frame.SpeedKmh).ToString("0");

        // 左侧 RPM
        var rpmWidth = numberFont.MeasureText(rpmText);
        var rpmUnitWidth = unitFont.MeasureText("RPM");
        var leftWidth = rpmWidth + GroupGap + rpmUnitWidth;
        var leftX = AxisX - SideGap - leftWidth;

        _textPaint.Color = Text;
        canvas.DrawText(rpmText, leftX, numberBaseline, numberFont, _textPaint);
        _textPaint.Color = Muted;
        canvas.DrawText("RPM", leftX + rpmWidth + GroupGap, unitBaseline, unitFont, _textPaint);

        // 右侧速度
        var speedWidth = numberFont.MeasureText(speedText);
        var speedUnitWidth = unitFont.MeasureText(frame.SpeedUnit);
        var rightX = AxisX + SideGap;

        _textPaint.Color = Text;
        canvas.DrawText(speedText, rightX, numberBaseline, numberFont, _textPaint);
        _textPaint.Color = Muted;
        canvas.DrawText(frame.SpeedUnit, rightX + speedWidth + GroupGap, unitBaseline, unitFont, _textPaint);
    }

    private void DrawDivider(SKCanvas canvas, float rowTop)
    {
        var top = rowTop + 1f;
        const float height = 44f;
        var bottom = top + height;
        var mid = (top + bottom) / 2f;
        const float halfWidth = 1.2f;

        using var path = new SKPath();
        path.MoveTo(AxisX, top);
        path.QuadTo(AxisX + halfWidth, mid, AxisX, bottom);
        path.QuadTo(AxisX - halfWidth, mid, AxisX, top);
        path.Close();

        _paint.Color = new SKColor(205, 211, 224, 70);
        canvas.DrawPath(path, _paint);
    }

    private void DrawPedals(SKCanvas canvas, in HudFrame frame, SKFont labelFont, SKFont percentFont, SKFont smallFont)
    {
        DrawPedal(canvas, 384f, "THR", frame.Throttle, Throttle, labelFont, percentFont, smallFont);
        DrawPedal(canvas, 422f, "BRK", frame.Brake, BrakeColor, labelFont, percentFont, smallFont);
    }

    private void DrawPedal(SKCanvas canvas, float x, string label, float ratio, SKColor color,
        SKFont labelFont, SKFont percentFont, SKFont smallFont)
    {
        const float top = 26f;
        const float bottom = 104f;
        const float width = 11f;

        _textPaint.Color = Muted;
        canvas.DrawText(label, x - 2f, 4f - labelFont.Metrics.Ascent, labelFont, _textPaint);

        _paint.Color = Track;
        canvas.DrawRoundRect(new SKRect(x, top, x + width, bottom), 5.5f, 5.5f, _paint);

        var value = Math.Clamp(ratio, 0f, 1f);
        if (value > 0.001f)
        {
            var h = (bottom - top) * value;
            _paint.Color = color;
            canvas.DrawRoundRect(new SKRect(x, bottom - h, x + width, bottom), 5.5f, 5.5f, _paint);
        }

        _textPaint.Color = Text;
        var percentText = MathF.Round(value * 100f).ToString("0");
        canvas.DrawText(percentText, x - 3f, 109f - percentFont.Metrics.Ascent, percentFont, _textPaint);
        var percentWidth = percentFont.MeasureText(percentText);

        _textPaint.Color = PercentText;
        canvas.DrawText("%", x - 3f + percentWidth + 2f, 112f - smallFont.Metrics.Ascent, smallFont, _textPaint);
    }
}
