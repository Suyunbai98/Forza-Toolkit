using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>预设 02 · 详实信息（580×210，单一科幻横条，深色底板可调）。</summary>
public sealed class DetailedInfoRenderer : IHudRenderer
{
    private const float DesignWidth = 580f;
    private const float DesignHeight = 210f;

    private const float BarX0 = 118f;
    private const float BarX1 = 462f;
    private const float BarHeight = 12f;
    private const float BarCut = 6f;

    private static readonly SKColor Text = SKColor.Parse("#E9EDF5");
    private static readonly SKColor Muted = SKColor.Parse("#8A93A6");
    private static readonly SKColor Dim = SKColor.Parse("#5A6374");
    private static readonly SKColor Accent = SKColor.Parse("#E4002B");
    private static readonly SKColor Track = new(255, 255, 255, 12);
    private static readonly SKColor ThrottleColor = SKColor.Parse("#34D399");
    private static readonly SKColor BrakeColor = SKColor.Parse("#FF5A6E");
    private static readonly SKColor ClutchColor = SKColor.Parse("#FFB020");
    private static readonly SKColor HandbrakeColor = SKColor.Parse("#A78BFA");

    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _text = new() { IsAntialias = true, Style = SKPaintStyle.Fill };

    private readonly SKFont _gearFont = new(HudFonts.Bold, 70f);
    private readonly SKFont _numberFont = new(HudFonts.SemiBold, 30f);
    private readonly SKFont _rpmFont = new(HudFonts.SemiBold, 30f);
    private readonly SKFont _labelFont = new(HudFonts.Medium, 9f);
    private readonly SKFont _unitFont = new(HudFonts.Medium, 9f);
    private readonly SKFont _smallFont = new(HudFonts.Medium, 10f);
    private readonly SKFont _percentFont = new(HudFonts.SemiBold, 10f);

    private readonly SKPaint _glowPaint = new()
    {
        IsAntialias = true,
        Color = new SKColor(255, 60, 90, 170),
        MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 3f),
    };

    private SKShader? _barShader;

    private SKImage? _staticLayer;
    private bool _hasStaticLayer;
    private (float Opacity, float Sx, float Sy) _staticKey;

    public string Name => "详实信息";

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Dispose()
    {
        _staticLayer?.Dispose();
        _staticLayer = null;
        _barShader?.Dispose();
        _barShader = null;
        _glowPaint.MaskFilter?.Dispose();
        _glowPaint.Dispose();
        _fill.Dispose();
        _stroke.Dispose();
        _text.Dispose();
        _gearFont.Dispose();
        _numberFont.Dispose();
        _rpmFont.Dispose();
        _labelFont.Dispose();
        _unitFont.Dispose();
        _smallFont.Dispose();
        _percentFont.Dispose();
    }

    public void Render(SKCanvas canvas, in HudFrame frame, float backdropOpacity)
    {
        var gearFont = _gearFont;
        var numberFont = _numberFont;
        var rpmFont = _rpmFont;
        var labelFont = _labelFont;
        var unitFont = _unitFont;
        var smallFont = _smallFont;
        var percentFont = _percentFont;

        // 静态图层：底板渐变/扫描线、分隔线、RPM 条框与底轨、标签与踏板底轨。
        EnsureStaticLayer(canvas, backdropOpacity);
        if (_staticLayer is not null)
            canvas.DrawImage(_staticLayer, new SKRect(0, 0, DesignWidth, DesignHeight));

        // 挡位
        var gearMetrics = gearFont.Metrics;
        var gearTop = 12f;
        _text.Color = Text;
        canvas.DrawText(frame.Gear, 18, gearTop - gearMetrics.Ascent, gearFont, _text);

        DrawRpmBarFill(canvas, frame, 52f);

        // RPM 数值
        _text.Color = Text;
        canvas.DrawText(frame.Rpm.ToString("N0"), 472, 18 - rpmFont.Metrics.Ascent, rpmFont, _text);

        DrawReadouts(canvas, frame, numberFont, labelFont, unitFont);
        DrawPedals(canvas, frame, labelFont, percentFont, unitFont);
    }

    private void DrawPlate(SKCanvas canvas, float opacity)
    {
        var alphaByte = (byte)Math.Clamp(opacity * 255f, 0f, 255f);

        if (alphaByte > 2)
        {
            using var plate = new SKPath();
            plate.AddRoundRect(new SKRect(0, 0, DesignWidth, DesignHeight), 14, 14);
            _fill.Color = new SKColor(10, 13, 20, alphaByte);
            canvas.DrawPath(plate, _fill);

            _stroke.Color = new SKColor(255, 255, 255, 22);
            _stroke.StrokeWidth = 1f;
            canvas.DrawPath(plate, _stroke);

            // 扫描线
            canvas.Save();
            canvas.ClipPath(plate, SKClipOperation.Intersect, true);
            _stroke.Color = new SKColor(255, 255, 255, 4);
            _stroke.StrokeWidth = 1f;
            for (var y = 2f; y < DesignHeight; y += 3.5f)
                canvas.DrawLine(8, y, DesignWidth - 8, y, _stroke);
            canvas.Restore();
        }
    }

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

        DrawPlate(c, backdropOpacity);

        _stroke.Color = new SKColor(255, 255, 255, 14);
        _stroke.StrokeWidth = 1f;
        c.DrawLine(18, 88, DesignWidth - 18, 88, _stroke);
        _stroke.Color = new SKColor(255, 255, 255, 12);
        c.DrawLine(18, 146, DesignWidth - 18, 146, _stroke);

        DrawRpmBarTrack(c, 52f);

        _text.Color = Muted;
        c.DrawText("RPM", 472, 52 - _unitFont.Metrics.Ascent, _unitFont, _text);

        DrawReadoutLabels(c);
        DrawPedalStatics(c);

        _staticLayer = surface.Snapshot();
        _staticKey = key;
        _hasStaticLayer = true;
    }

    private void DrawRpmBarTrack(SKCanvas canvas, float centerY)
    {
        var top = centerY - BarHeight / 2f;
        var bottom = centerY + BarHeight / 2f;

        using var outer = Chamfer(BarX0 - 4, BarX1 + 4, top - 4, bottom + 4, BarCut);
        _stroke.Color = new SKColor(255, 255, 255, 26);
        _stroke.StrokeWidth = 1f;
        canvas.DrawPath(outer, _stroke);

        using var track = Chamfer(BarX0, BarX1, top, bottom, BarCut);
        _fill.Color = Track;
        canvas.DrawPath(track, _fill);
    }

    private void DrawReadoutLabels(SKCanvas canvas)
    {
        _text.Color = Muted;
        canvas.DrawText("SPEED", 18, 98 - _labelFont.Metrics.Ascent, _labelFont, _text);
        canvas.DrawText("POWER", 158, 98 - _labelFont.Metrics.Ascent, _labelFont, _text);
        canvas.DrawText("TORQUE", 298, 98 - _labelFont.Metrics.Ascent, _labelFont, _text);
        canvas.DrawText("BOOST", 438, 98 - _labelFont.Metrics.Ascent, _labelFont, _text);
    }

    private void DrawPedalStatics(SKCanvas canvas)
    {
        const float width = 84f;
        const float top = 172f;
        const float height = 6f;

        _text.Color = Muted;
        foreach (var (x, label) in new[] { (18f, "THR"), (158f, "BRK"), (298f, "CLU"), (438f, "HBR") })
        {
            canvas.DrawText(label, x, 156 - _labelFont.Metrics.Ascent, _labelFont, _text);
            using var track = Chamfer(x, x + width, top, top + height, 3f);
            _fill.Color = Track;
            canvas.DrawPath(track, _fill);
        }
    }

    private void DrawRpmBarFill(SKCanvas canvas, in HudFrame frame, float centerY)
    {
        var top = centerY - BarHeight / 2f;
        var bottom = centerY + BarHeight / 2f;

        var ratio = Math.Clamp(frame.RpmRatio, 0f, 1f);
        if (ratio <= 0.001f) return;

        var fillWidth = (BarX1 - BarX0) * ratio;
        var fillEnd = BarX0 + fillWidth;
        using var fill = Chamfer(BarX0, Math.Max(BarX0 + 1, fillEnd), top, bottom, BarCut);

        _barShader ??= SKShader.CreateLinearGradient(
            new SKPoint(BarX0, 0), new SKPoint(BarX1, 0),
            [SKColor.Parse("#F2F5FA"), Accent],
            null, SKShaderTileMode.Clamp);

        _fill.Color = SKColors.White;
        _fill.Shader = _barShader;
        canvas.DrawPath(fill, _fill);
        _fill.Shader = null;

        // 前沿光带
        canvas.DrawRect(new SKRect(fillEnd - 1, top, fillEnd + 4, bottom), _glowPaint);
    }

    private void DrawReadouts(SKCanvas canvas, in HudFrame frame, SKFont numberFont, SKFont labelFont, SKFont unitFont)
    {
        DrawReadout(canvas, 18, "SPEED", frame.SpeedKmh.ToString("0"), frame.SpeedUnit, numberFont, labelFont, unitFont);
        DrawReadout(canvas, 158, "POWER", frame.PowerValue.ToString("0"), frame.PowerUnit, numberFont, labelFont, unitFont);
        DrawReadout(canvas, 298, "TORQUE", frame.TorqueValue.ToString("0"), "Nm", numberFont, labelFont, unitFont);
        DrawReadout(canvas, 438, "BOOST", frame.BoostBar.ToString("0.00"), "bar", numberFont, labelFont, unitFont);
    }

    private void DrawReadout(SKCanvas canvas, float x, string label, string value, string unit,
        SKFont numberFont, SKFont labelFont, SKFont unitFont)
    {
        _text.Color = Text;
        canvas.DrawText(value, x, 112 - numberFont.Metrics.Ascent, numberFont, _text);

        var width = numberFont.MeasureText(value);
        _text.Color = Muted;
        canvas.DrawText(unit, x + width + 5, 112 + 18f - unitFont.Metrics.Ascent, unitFont, _text);
    }

    private void DrawPedals(SKCanvas canvas, in HudFrame frame, SKFont labelFont, SKFont percentFont, SKFont unitFont)
    {
        DrawPedal(canvas, 18, "THR", frame.Throttle, ThrottleColor, labelFont, percentFont, unitFont);
        DrawPedal(canvas, 158, "BRK", frame.Brake, BrakeColor, labelFont, percentFont, unitFont);
        DrawPedal(canvas, 298, "CLU", frame.Clutch, ClutchColor, labelFont, percentFont, unitFont);
        DrawPedal(canvas, 438, "HBR", frame.Handbrake, HandbrakeColor, labelFont, percentFont, unitFont);
    }

    private void DrawPedal(SKCanvas canvas, float x, string label, float ratio, SKColor color,
        SKFont labelFont, SKFont percentFont, SKFont unitFont)
    {
        const float width = 84f;
        const float top = 172f;
        const float height = 6f;

        var value = Math.Clamp(ratio, 0f, 1f);
        if (value > 0.001f)
        {
            using var fill = Chamfer(x, x + Math.Max(2, width * value), top, top + height, 3f);
            _fill.Color = color;
            canvas.DrawPath(fill, _fill);
        }

        _text.Color = Text;
        var percent = MathF.Round(value * 100f).ToString("0");
        canvas.DrawText(percent, x + width + 7, 162 - percentFont.Metrics.Ascent, percentFont, _text);

        var percentWidth = percentFont.MeasureText(percent);
        _text.Color = Dim;
        canvas.DrawText("%", x + width + 7 + percentWidth + 2, 165 - unitFont.Metrics.Ascent, unitFont, _text);
    }

    private static SKPath Chamfer(float x0, float x1, float y0, float y1, float cut)
    {
        var path = new SKPath();
        path.MoveTo(x0 + cut, y0);
        path.LineTo(x1, y0);
        path.LineTo(x1, y1 - cut);
        path.LineTo(x1 - cut, y1);
        path.LineTo(x0, y1);
        path.LineTo(x0, y0 + cut);
        path.Close();
        return path;
    }
}
