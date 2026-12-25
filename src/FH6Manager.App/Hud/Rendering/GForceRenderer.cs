using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>副 HUD · G 值表（220×290）。</summary>
public sealed class GForceRenderer : IDisposable
{
    public const float DesignWidth = 220f;
    public const float DesignHeight = 290f;

    private const float CenterX = 110f;
    private const float CenterY = 110f;
    private const float Radius = 95f;

    private static readonly SKColor Text = SKColor.Parse("#F2F5FA");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly SKFont _gFont = new(HudFonts.SemiBold, 20f);
    private readonly SKFont _valueFont = new(HudFonts.SemiBold, 14f);

    private readonly Queue<TrailPoint> _trail = new();
    private TrailPoint _lastTrailPoint;
    private const int MaxTrail = 160;

    private SKImage? _staticLayer;
    private bool _hasStaticLayer;
    private (float Opacity, float Sx, float Sy) _staticKey;

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Render(SKCanvas canvas, float lateralG, float longitudinalG,
        float currentG, float maxG, string colorHex,
        bool trailEnabled, double trailSeconds, float backdropOpacity)
    {
        var color = ParseColor(colorHex);

        // 静态图层：底板、网格、G 标签。仅在透明度或物理缩放变化时重建。
        EnsureStaticLayer(canvas, backdropOpacity);
        if (_staticLayer is not null)
            canvas.DrawImage(_staticLayer, new SKRect(0, 0, DesignWidth, DesignHeight));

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

        // 动态文字
        DrawCentered(canvas, $"G     {currentG:0.00}", _valueFont, CenterY + Radius + 30f, Text);
        DrawCentered(canvas, $"MAX  {maxG:0.00}", _valueFont, CenterY + Radius + 56f, Muted);
    }

    /// <summary>轨迹队列里是否还有点（含已过期但尚未被 Render 清理的点）。</summary>
    public bool HasActiveGForceTrail => _trail.Count > 0;

    public void ResetTrail() => _trail.Clear();

    private void EnsureStaticLayer(SKCanvas canvas, float backdropOpacity)
    {
        var matrix = canvas.TotalMatrix;
        var sx = matrix.ScaleX;
        var sy = matrix.ScaleY;
        var key = (backdropOpacity, sx, sy);
        if (_hasStaticLayer && _staticLayer is not null && _staticKey == key) return;

        _staticLayer?.Dispose();
        var w = Math.Max(1, (int)Math.Ceiling(DesignWidth * sx));
        var h = Math.Max(1, (int)Math.Ceiling(DesignHeight * sy));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(sx, sy);

        var alpha = (byte)Math.Clamp(backdropOpacity * 255f, 0f, 255f);
        if (alpha > 2)
        {
            _fill.Color = new SKColor(7, 9, 14, alpha);
            c.DrawCircle(CenterX, CenterY, Radius + 4f, _fill);
        }

        _stroke.Style = SKPaintStyle.Stroke;
        _stroke.StrokeWidth = 1f;
        _stroke.Color = new SKColor(255, 255, 255, 26);
        c.DrawCircle(CenterX, CenterY, Radius, _stroke);

        for (var g = 0.5f; g <= 2.0f; g += 0.5f)
        {
            _stroke.Color = new SKColor(255, 255, 255, 22);
            c.DrawCircle(CenterX, CenterY, Radius * g / 2f, _stroke);
        }

        _stroke.Color = new SKColor(255, 255, 255, 18);
        c.DrawLine(CenterX - Radius, CenterY, CenterX + Radius, CenterY, _stroke);
        c.DrawLine(CenterX, CenterY - Radius, CenterX, CenterY + Radius, _stroke);

        _text.Color = Muted;
        c.DrawText("G", CenterX - 82f, CenterY - Radius + 18f, _gFont, _text);

        _staticLayer = surface.Snapshot();
        _staticKey = key;
        _hasStaticLayer = true;
    }

    public void Dispose()
    {
        _staticLayer?.Dispose();
        _staticLayer = null;
        _fill.Dispose();
        _stroke.Dispose();
        _text.Dispose();
        _gFont.Dispose();
        _valueFont.Dispose();
    }

    private void AddTrail(float lateral, float longitudinal, double trailSeconds)
    {
        var now = Environment.TickCount64;

        // 用字段缓存上一个点，避免每帧对 Queue 做 O(n) 的 Last() 枚举。
        if (_trail.Count == 0 ||
            Math.Abs(_lastTrailPoint.Lateral - lateral) > 0.02f ||
            Math.Abs(_lastTrailPoint.Longitudinal - longitudinal) > 0.02f)
        {
            _lastTrailPoint = new TrailPoint(lateral, longitudinal, now);
            _trail.Enqueue(_lastTrailPoint);
        }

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
