using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>副 HUD · G 值表（220×290）。</summary>
public sealed class GForceRenderer
{
    public const float DesignWidth = 220f;
    public const float DesignHeight = 290f;

    private const float CenterX = 110f;
    private const float CenterY = 110f;
    private const float Radius = 95f;

    private static readonly SKColor Text = SKColor.Parse("#F2F5FA");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Dim = SKColor.Parse("#5A6274");

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly SKFont _gFont = new(HudFonts.SemiBold, 20f);
    private readonly SKFont _valueFont = new(HudFonts.SemiBold, 14f);
    private readonly SKFont _smallFont = new(HudFonts.Medium, 11f);
    private readonly SKFont _peakFont = new(HudFonts.Medium, 10f);

    private readonly Queue<TrailPoint> _trail = new();
    private const int MaxTrail = 160;

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Render(SKCanvas canvas, float lateralG, float longitudinalG,
        float peakLateral, float peakLongitudinal, string colorHex,
        bool trailEnabled, double trailSeconds, float backdropOpacity)
    {
        var color = ParseColor(colorHex);

        var alpha = (byte)Math.Clamp(backdropOpacity * 255f, 0f, 255f);
        if (alpha > 2)
        {
            _fill.Color = new SKColor(7, 9, 14, alpha);
            canvas.DrawCircle(CenterX, CenterY, Radius + 4f, _fill);
        }

        // 网格
        _stroke.Style = SKPaintStyle.Stroke;
        _stroke.StrokeWidth = 1f;
        _stroke.Color = new SKColor(255, 255, 255, 26);
        canvas.DrawCircle(CenterX, CenterY, Radius, _stroke);

        for (var g = 0.5f; g <= 2.0f; g += 0.5f)
        {
            _stroke.Color = new SKColor(255, 255, 255, 22);
            canvas.DrawCircle(CenterX, CenterY, Radius * g / 2f, _stroke);
        }

        _stroke.Color = new SKColor(255, 255, 255, 18);
        canvas.DrawLine(CenterX - Radius, CenterY, CenterX + Radius, CenterY, _stroke);
        canvas.DrawLine(CenterX, CenterY - Radius, CenterX, CenterY + Radius, _stroke);

        // 轨迹
        if (trailEnabled)
        {
            AddTrail(lateralG, longitudinalG, trailSeconds);
            var now = Environment.TickCount64;
            foreach (var point in _trail)
            {
                var age = (now - point.TimeMs) / 1000.0;
                var t = Math.Clamp(1.0 - age / Math.Max(0.1, trailSeconds), 0.0, 1.0);
                if (t <= 0) continue;

                var x = CenterX + Math.Clamp(point.Lateral / 2f, -1f, 1f) * Radius;
                var y = CenterY - Math.Clamp(point.Longitudinal / 2f, -1f, 1f) * Radius;
                var r = 1.2f + 2.4f * (float)t;
                _fill.Color = color.WithAlpha((byte)(40 + 150 * t));
                canvas.DrawCircle(x, y, r, _fill);
            }

            while (_trail.Count > MaxTrail) _trail.Dequeue();
        }
        else
        {
            _trail.Clear();
        }

        // 当前点
        var dotX = CenterX + Math.Clamp(lateralG / 2f, -1f, 1f) * Radius;
        var dotY = CenterY - Math.Clamp(longitudinalG / 2f, -1f, 1f) * Radius;

        _fill.Color = color.WithAlpha(45);
        canvas.DrawCircle(dotX, dotY, 11f, _fill);
        _fill.Color = color;
        canvas.DrawCircle(dotX, dotY, 6f, _fill);
        _fill.Color = SKColors.White;
        canvas.DrawCircle(dotX, dotY, 2.2f, _fill);

        // 文字
        _text.Color = Muted;
        canvas.DrawText("G", CenterX - 82f, CenterY - Radius + 18f, _gFont, _text);

        DrawCentered(canvas, $"LAT  {lateralG:+0.00;-0.00;0.00}", _valueFont, CenterY + Radius + 18f, Muted);
        DrawCentered(canvas, $"LONG {longitudinalG:+0.00;-0.00;0.00}", _valueFont, CenterY + Radius + 38f, Muted);
        DrawCentered(canvas, $"PEAK {MathF.Max(MathF.Abs(peakLateral), MathF.Abs(peakLongitudinal)):0.00} g", _peakFont, CenterY + Radius + 56f, Dim);
        DrawCentered(canvas, "±2.0 g", _smallFont, CenterY + Radius + 72f, Dim);
    }

    public void ResetTrail() => _trail.Clear();

    private void AddTrail(float lateral, float longitudinal, double trailSeconds)
    {
        var now = Environment.TickCount64;
        var last = _trail.Count > 0 ? _trail.Last() : default;
        if (_trail.Count == 0 || Math.Abs(last.Lateral - lateral) > 0.02f || Math.Abs(last.Longitudinal - longitudinal) > 0.02f)
            _trail.Enqueue(new TrailPoint(lateral, longitudinal, now));

        while (_trail.Count > 0 && (now - _trail.Peek().TimeMs) / 1000.0 > trailSeconds)
            _trail.Dequeue();

        while (_trail.Count > MaxTrail) _trail.Dequeue();
    }

    private void DrawCentered(SKCanvas canvas, string text, SKFont font, float baseline, SKColor color)
    {
        _text.Color = color;
        var width = font.MeasureText(text);
        canvas.DrawText(text, CenterX - width / 2f, baseline, font, _text);
    }

    private static SKColor ParseColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex) && SKColor.TryParse(hex, out var color))
            return color;

        return SKColor.Parse("#34D399");
    }

    private readonly record struct TrailPoint(float Lateral, float Longitudinal, long TimeMs);
}
