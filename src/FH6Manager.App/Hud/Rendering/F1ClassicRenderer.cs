using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>预设 03 · 现代F1（520×520，圆形仪表）。</summary>
public sealed class F1ClassicRenderer : IHudRenderer
{
    private const float DesignWidth = 520f;
    private const float DesignHeight = 520f;
    private const float CenterX = 260f;
    private const float CenterY = 260f;

    private const float StartAngle = 135f;
    private const float SweepAngle = 270f;

    private const float ThrottleZoneRatio = 0.65f;
    private const float BrakeZoneRatio = 0.35f;
    private const float ZoneGapDegrees = 8f;

    private const float SpeedRadius = 225f;
    private const float ThrottleRadius = 183f;

    private static readonly SKColor Text = SKColor.Parse("#F2F5FA");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Blue = SKColor.Parse("#2E6BFF");
    private static readonly SKColor Green = SKColor.Parse("#22C55E");
    private static readonly SKColor Red = SKColor.Parse("#FF4D4F");
    private static readonly SKColor Track = SKColor.Parse("#050505");
    private static readonly SKColor Panel = SKColor.Parse("#0A0D14");

    private static readonly int[] SpeedLabelsKmh = [0, 60, 120, 180, 240, 300, 350];
    private static readonly int[] SpeedLabelsMph = [0, 40, 80, 120, 160, 200, 220];
    private static readonly string[] ThrottleChars = ["T", "H", "R", "O", "T", "T", "L", "E"];
    private static readonly string[] BrakeChars = ["B", "R", "A", "K", "E"];

    private SKImage? _staticLayer;
    private bool _hasStaticLayer;
    private (float Opacity, bool Mph, float Sx, float Sy) _staticKey;

    private SKImage? _overlayLayer;
    private (float Sx, float Sy) _overlayKey;

    private readonly SKPaint _arc = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
    };

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly SKFont _labelFont = new(HudFonts.Medium, 11f);
    private readonly SKFont _unitFont = new(HudFonts.Medium, 14f);
    private readonly SKFont _smallFont = new(HudFonts.Medium, 12f);
    private readonly SKFont _arcLabelFont = new(HudFonts.Bold, 16f);
    private readonly SKFont _speedFont = new(HudFonts.Stencil, 94f);
    private readonly SKFont _rpmFont = new(HudFonts.Stencil, 44f);
    private readonly SKFont _gearFont = new(HudFonts.Stencil, 42f);
    private readonly SKFont _gearLabelFont = new(HudFonts.Medium, 14f);
    private readonly SKFont _drsFont = new(HudFonts.Bold, 16f);

    public string Name => "现代F1";

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Dispose()
    {
        _staticLayer?.Dispose();
        _staticLayer = null;
        _overlayLayer?.Dispose();
        _overlayLayer = null;
        _arc.Dispose();
        _fill.Dispose();
        _text.Dispose();
        _labelFont.Dispose();
        _unitFont.Dispose();
        _smallFont.Dispose();
        _arcLabelFont.Dispose();
        _speedFont.Dispose();
        _rpmFont.Dispose();
        _gearFont.Dispose();
        _gearLabelFont.Dispose();
        _drsFont.Dispose();
    }

    public void Render(SKCanvas canvas, in HudFrame frame, float backdropOpacity)
    {
        var labelFont = _labelFont;
        var unitFont = _unitFont;
        var smallFont = _smallFont;
        var arcLabelFont = _arcLabelFont;
        var speedFont = _speedFont;
        var rpmFont = _rpmFont;
        var gearFont = _gearFont;
        var gearLabelFont = _gearLabelFont;
        var drsFont = _drsFont;

        var mph = frame.SpeedUnit.Equals("MPH", StringComparison.OrdinalIgnoreCase);
        var maxSpeed = mph ? 220f : 350f;
        var speedRatio = Math.Clamp(frame.SpeedKmh / maxSpeed, 0f, 1f);

        // 第二圈拆分：油门 65% + 刹车 35%，中间留缝
        var throttleZoneStart = StartAngle;
        var throttleZoneSweep = SweepAngle * ThrottleZoneRatio - ZoneGapDegrees / 2f;
        var brakeZoneStart = StartAngle + SweepAngle * ThrottleZoneRatio + ZoneGapDegrees / 2f;
        var brakeZoneSweep = SweepAngle * BrakeZoneRatio - ZoneGapDegrees / 2f;

        // 静态图层：底板圆盘 + 内外圆弧轨道 + RPM 标签。
        EnsureStaticLayer(canvas, backdropOpacity, mph, throttleZoneStart, throttleZoneSweep,
            brakeZoneStart, brakeZoneSweep);
        if (_staticLayer is not null)
            canvas.DrawImage(_staticLayer, new SKRect(0, 0, DesignWidth, DesignHeight));

        // 动态：速度进度弧与刻度
        DrawRing(canvas, SpeedRadius, 30f, StartAngle, SweepAngle * speedRatio, Blue);
        DrawSpeedLabels(canvas, labelFont, mph, speedRatio);

        DrawRing(canvas, ThrottleRadius, 24f, throttleZoneStart,
            throttleZoneSweep * Math.Clamp(frame.Throttle, 0f, 1f), Green);

        if (frame.Brake > 0.01f)
        {
            var brakeFill = brakeZoneSweep * Math.Clamp(frame.Brake, 0f, 1f);
            // 从右侧底部向上生长
            DrawRing(canvas, ThrottleRadius, 24f,
                brakeZoneStart + brakeZoneSweep - brakeFill, brakeFill, Red);
        }

        // 文字浮层必须画在绿/红进度弧之后：恢复「文字在弧线之上」的原始图层顺序。
        EnsureOverlayLayer(canvas, throttleZoneStart, throttleZoneSweep, brakeZoneStart, brakeZoneSweep);
        if (_overlayLayer is not null)
            canvas.DrawImage(_overlayLayer, new SKRect(0, 0, DesignWidth, DesignHeight));

        // 中央数据
        DrawCentered(canvas, MathF.Round(frame.SpeedKmh).ToString("0"), speedFont, CenterX, 238, Text);
        DrawCentered(canvas, frame.SpeedUnit, unitFont, CenterX, 262, Muted);
        DrawCentered(canvas, frame.Rpm.ToString("0"), rpmFont, CenterX, 326, Text);

        DrawDrs(canvas, drsFont, frame.DrsSupported, frame.DrsActive);

        // 档位：GEAR 对齐数字腰部，整体上抬
        var gearText = frame.Gear;
        var gearWidth = gearFont.MeasureText(gearText);
        var labelWidth = gearLabelFont.MeasureText("GEAR");
        var totalWidth = labelWidth + 12 + gearWidth;
        var startX = CenterX - totalWidth / 2f;
        var gearBaseline = 432f;
        var gearCenterY = gearBaseline - gearFont.Metrics.CapHeight / 2f;
        var labelBaseline = gearCenterY + gearLabelFont.Metrics.CapHeight / 2f;

        _text.Color = Muted;
        canvas.DrawText("GEAR", startX, labelBaseline, gearLabelFont, _text);
        _text.Color = Text;
        canvas.DrawText(gearText, startX + labelWidth + 12, gearBaseline, gearFont, _text);
    }

    private void EnsureStaticLayer(SKCanvas canvas, float backdropOpacity, bool mph,
        float throttleZoneStart, float throttleZoneSweep, float brakeZoneStart, float brakeZoneSweep)
    {
        var matrix = canvas.TotalMatrix;
        var sx = matrix.ScaleX;
        var sy = matrix.ScaleY;
        var key = (backdropOpacity, mph, sx, sy);
        if (_hasStaticLayer && _staticLayer is not null && _staticKey == key) return;

        _staticLayer?.Dispose();
        var w = Math.Max(1, (int)Math.Ceiling(DesignWidth * sx));
        var h = Math.Max(1, (int)Math.Ceiling(DesignHeight * sy));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(sx, sy);

        DrawBackplate(c, backdropOpacity);
        DrawRing(c, SpeedRadius, 30f, StartAngle, SweepAngle, Track);
        DrawRing(c, ThrottleRadius, 24f, throttleZoneStart, throttleZoneSweep, Track);
        DrawRing(c, ThrottleRadius, 24f, brakeZoneStart, brakeZoneSweep, Track);
        DrawCentered(c, "RPM", _smallFont, CenterX, 346, Muted);

        _staticLayer = surface.Snapshot();
        _staticKey = key;
        _hasStaticLayer = true;
    }

    /// <summary>弧形文字单独作为叠加层缓存：仅随物理缩放失效，画在进度弧之后保持原图层顺序。</summary>
    private void EnsureOverlayLayer(SKCanvas canvas,
        float throttleZoneStart, float throttleZoneSweep, float brakeZoneStart, float brakeZoneSweep)
    {
        var matrix = canvas.TotalMatrix;
        var sx = matrix.ScaleX;
        var sy = matrix.ScaleY;
        var key = (sx, sy);
        if (_overlayLayer is not null && _overlayKey == key) return;

        _overlayLayer?.Dispose();
        var w = Math.Max(1, (int)Math.Ceiling(DesignWidth * sx));
        var h = Math.Max(1, (int)Math.Ceiling(DesignHeight * sy));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(sx, sy);

        DrawCurvedText(c, ThrottleChars, ThrottleRadius,
            throttleZoneStart + throttleZoneSweep * 0.5f, _arcLabelFont, Text);
        DrawCurvedText(c, BrakeChars, ThrottleRadius,
            brakeZoneStart + brakeZoneSweep * 0.5f, _arcLabelFont, Text);

        _overlayLayer = surface.Snapshot();
        _overlayKey = key;
    }

    private void DrawRing(SKCanvas canvas, float radius, float thickness, float start, float sweep, SKColor color)
    {
        if (MathF.Abs(sweep) < 0.1f) return;

        _arc.StrokeWidth = thickness;
        _arc.Color = color;
        var rect = new SKRect(CenterX - radius, CenterY - radius, CenterX + radius, CenterY + radius);
        canvas.DrawArc(rect, start, sweep, false, _arc);
    }

    private void DrawBackplate(SKCanvas canvas, float backdropOpacity)
    {
        var alpha = (byte)Math.Clamp(backdropOpacity * 255f, 0f, 255f);
        if (alpha <= 2) return;

        _fill.Color = new SKColor(5, 7, 12, alpha);
        canvas.DrawCircle(CenterX, CenterY, SpeedRadius + 15f, _fill);
    }

    private void DrawSpeedLabels(SKCanvas canvas, SKFont font, bool mph, float ratio)
    {
        var max = mph ? 220 : 350;
        var labels = mph ? SpeedLabelsMph : SpeedLabelsKmh;

        foreach (var value in labels)
        {
            var angle = StartAngle + SweepAngle * (value / (float)max);
            var text = value.ToString();
            _text.Color = value / (float)max <= ratio ? new SKColor(235, 240, 250) : new SKColor(120, 130, 150);
            DrawCurvedTextAt(canvas, text, SpeedRadius, angle, font, _text.Color);
        }
    }

    private void DrawCurvedText(SKCanvas canvas, string[] chars, float radius, float centerAngle, SKFont font, SKColor color)
    {
        const float tracking = 1.6f;

        // 传入预先拆好的静态字符数组（THROTTLE / BRAKE），避免每帧拆分子串。
        var widths = new float[chars.Length];
        var total = tracking * Math.Max(0, chars.Length - 1);
        for (var i = 0; i < chars.Length; i++)
        {
            widths[i] = font.MeasureText(chars[i]);
            total += widths[i];
        }

        var angularTotal = total / radius * 180f / MathF.PI;
        var angle = centerAngle - angularTotal / 2f;

        for (var i = 0; i < chars.Length; i++)
        {
            var charAngle = angle + widths[i] / radius * 180f / MathF.PI / 2f;
            DrawCurvedTextAt(canvas, chars[i], radius, charAngle, font, color, widths[i]);
            angle += (widths[i] + tracking) / radius * 180f / MathF.PI;
        }
    }

    private void DrawCurvedTextAt(SKCanvas canvas, string text, float radius, float angle, SKFont font, SKColor color, float? width = null)
    {
        var rad = angle * MathF.PI / 180f;
        var x = CenterX + radius * MathF.Cos(rad);
        var y = CenterY + radius * MathF.Sin(rad);

        canvas.Save();
        canvas.Translate(x, y);
        canvas.RotateDegrees(angle + 90);
        _text.Color = color;
        var textWidth = width ?? font.MeasureText(text);
        canvas.DrawText(text, -textWidth / 2, font.Metrics.CapHeight / 2, font, _text);
        canvas.Restore();
    }

    private void DrawCentered(SKCanvas canvas, string text, SKFont font, float x, float baseline, SKColor color)
    {
        _text.Color = color;
        var width = font.MeasureText(text);
        canvas.DrawText(text, x - width / 2, baseline, font, _text);
    }

    private void DrawDrs(SKCanvas canvas, SKFont font, bool supported, bool active)
    {
        const float width = 84f;
        const float height = 26f;
        var left = CenterX - width / 2;
        var top = 368f;
        var rect = new SKRect(left, top, left + width, top + height);

        if (active)
        {
            _fill.Color = Green;
            canvas.DrawRoundRect(rect, 6, 6, _fill);
            _text.Color = SKColors.White;
        }
        else
        {
            _fill.Color = new SKColor(16, 20, 30, 235);
            canvas.DrawRoundRect(rect, 6, 6, _fill);

            _arc.StrokeWidth = 1f;
            _arc.Color = supported
                ? new SKColor(255, 255, 255, 60)
                : new SKColor(255, 255, 255, 20);
            canvas.DrawRoundRect(rect, 6, 6, _arc);

            _text.Color = supported ? Muted : new SKColor(78, 86, 104);
        }

        var textWidth = font.MeasureText("DRS");
        canvas.DrawText("DRS", CenterX - textWidth / 2, top + height / 2 + 5, font, _text);
    }
}
