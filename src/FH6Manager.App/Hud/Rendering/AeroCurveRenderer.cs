using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>
/// 预设 04「流光弧影」：烟熏曲面玻璃底板 + 直轨接右侧上翘扇形弧轨 + 3 位前导零暗显车速。
/// 静态底板与 32 格漫游槽/满格发光层离屏烘焙，每帧只做 DrawImage + 矢量点亮 + 文字。
/// </summary>
public sealed class AeroCurveRenderer : IHudRenderer
{
    public const float DesignWidth = 580f;
    public const float DesignHeight = 136f;

    private const int SegmentCount = 32;
    private const int StraightCount = 22;
    private const int RedlineStart = 26;

    // 直轨：22 格前倾平行四边形，底边 116 / 顶边 102。
    private const float StraightStartX = 152f;
    private const float StraightStep = 11.5f;
    private const float StraightWidth = 7.5f;
    private const float StraightTopY = 102f;
    private const float StraightBottomY = 116f;
    private const float StraightTopShift = 4.8f;

    // 右侧上翘弧轨：四分之一椭圆（底部水平切线 → 右上约 68° 切线）。
    private const float ArcCenterX = 400f;
    private const float ArcCenterY = 50f;
    private const float ArcOuterRx = 149f;
    private const float ArcOuterRy = 66f;
    private const float ArcThickness = 14f;
    private const float ArcStartDeg = 90f;
    private const float ArcEndDeg = 10f;

    private static readonly (float T, SKColor Color)[] Palette =
    [
        (0.00f, SKColor.Parse("#1A78FF")),
        (0.55f, SKColor.Parse("#1CE5CF")),
        (0.74f, SKColor.Parse("#A8725E")),
        (0.84f, SKColor.Parse("#FF2030")),
        (1.00f, SKColor.Parse("#FF2030")),
    ];

    private static readonly SKColor TextBright = SKColors.White;
    private static readonly SKColor TextDim = new(255, 255, 255, 145);
    private static readonly SKColor TextSub = new(235, 240, 248, 220);
    private static readonly SKColor TextShadow = new(0, 0, 0, 115);
    private static readonly SKColor RedlineGear = SKColor.Parse("#FF3040");

    private static readonly string[] Digits = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
    private const float GlowPad = 14f;

    private const float GearX = 175f;
    private const float DividerX = 228f;
    private const float DigitsLeft = 243f;
    private const float UnitX = 367f;
    private const float GearBaseline = 87f;
    private const float DigitBaseline = 87f;
    private const float UnitBaseline = 68f;
    private const float RpmBaseline = 94f;
    private const float SkewPivotY = 64f;
    private const float SkewX = -0.18f;

    private readonly SKPath _shellPath;
    private readonly SKPath[] _segments = new SKPath[SegmentCount];
    private readonly SKPath[] _glowClips = new SKPath[SegmentCount + 1];
    private readonly SKColor[] _segmentColors = new SKColor[SegmentCount];
    private SKImage? _staticLayer;
    private SKImage? _litGlowLayer;
    private float _cachedBackdrop = -1f;
    private float _cachedScaleX = -1f;
    private float _cachedScaleY = -1f;
    private bool _disposed;

    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _strokePaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1.2f,
        Color = new SKColor(12, 16, 22, 235),
    };
    private readonly SKPaint _subTextPaint = new() { IsAntialias = true, Color = TextSub };
    private readonly SKPaint _shadowTextPaint = new() { IsAntialias = true, Color = TextShadow };
    private readonly SKPaint _dividerPaint = new() { IsAntialias = true, StrokeWidth = 2.0f, Color = new SKColor(190, 200, 215, 160) };
    private readonly SKPaint _imagePaint = new() { IsAntialias = true };
    private readonly SKPaint _staleLayerPaint = new() { Color = new SKColor(255, 255, 255, 140) };

    private readonly SKFont _gearFont = new(HudFonts.Bold, 62f);
    private readonly SKFont _digitFont = new(HudFonts.Bold, 62f);
    private readonly SKFont _unitFont = new(HudFonts.SemiBold, 17f);
    private readonly SKFont _rpmFont = new(HudFonts.SemiBold, 17f);
    private readonly SKFont _watermarkFont = new(HudFonts.Bold, 15f);
    private readonly float _digitSlotWidth;

    public AeroCurveRenderer()
    {
        _shellPath = BuildShellPath();
        _digitSlotWidth = MathF.Ceiling(Enumerable.Range(0, 10).Max(d => _digitFont.MeasureText(d.ToString()))) + 2f;
        BuildSegmentsAndPalette();
        _litGlowLayer = BakeLitGlowLayer();
    }

    public string Name => "流光弧影";

    public SKSize DesignSize => new(DesignWidth, DesignHeight);

    public void Render(SKCanvas canvas, in HudFrame frame, float backdropOpacity)
    {
        if (_disposed) return;

        EnsureStaticLayer(canvas, backdropOpacity);

        var layer = frame.Stale ? canvas.SaveLayer(_staleLayerPaint) : 0;
        try
        {
            if (_staticLayer is not null)
                canvas.DrawImage(_staticLayer, new SKRect(0, 0, DesignWidth, DesignHeight));

            var ratio = frame.Stale || !float.IsFinite(frame.RpmRatio) ? 0f : Math.Clamp(frame.RpmRatio, 0f, 1f);
            var active = (int)MathF.Round(ratio * SegmentCount);
            active = Math.Clamp(active, 0, SegmentCount);

            // 1) 按活跃格数裁剪预烘焙发光层（零实时模糊）。
            if (active > 0 && _litGlowLayer is not null)
            {
                canvas.Save();
                canvas.ClipPath(_glowClips[active], antialias: true);
                canvas.DrawImage(_litGlowLayer, new SKRect(0, 0, DesignWidth, DesignHeight));
                canvas.Restore();
            }

            // 2) 点亮格的纯色填充 + 1.2px 深黑描边。
            var blinkRed = frame.Redline && frame.Blink;
            for (var i = 0; i < active; i++)
            {
                var color = _segmentColors[i];
                if (blinkRed && i >= RedlineStart) color = new SKColor(255, 68, 76);
                _fillPaint.Color = color;
                canvas.DrawPath(_segments[i], _fillPaint);
                canvas.DrawPath(_segments[i], _strokePaint);
            }

            // 3) 斜体主读数。
            DrawReadout(canvas, frame);
        }
        finally
        {
            if (frame.Stale) canvas.RestoreToCount(layer);
        }
    }

    private void DrawReadout(SKCanvas canvas, in HudFrame frame)
    {
        var stale = frame.Stale;
        var speed = stale || !float.IsFinite(frame.SpeedKmh) ? 0 : Math.Max(0, (int)MathF.Round(frame.SpeedKmh));
        var gear = stale ? "-" : (string.IsNullOrEmpty(frame.Gear) ? "N" : frame.Gear);
        var gearColor = frame.Redline && frame.Blink && !stale ? RedlineGear : TextBright;

        canvas.Save();
        canvas.Translate(0, SkewPivotY);
        canvas.Skew(SkewX, 0);
        canvas.Translate(0, -SkewPivotY);

        // 挡位（固定锚点）
        DrawTextShadowed(canvas, gear, GearX, GearBaseline, _gearFont, gearColor);

        // 斜竖分隔线
        canvas.DrawLine(DividerX, 39f, DividerX, 88f, _dividerPaint);

        // 3 位固定等宽车速槽位；超 999 按实际位数左扩（右对齐到槽位终点），零堆分配。
        Span<int> digitBuf = stackalloc int[10];
        var digitCount = 0;
        var remaining = speed;
        do
        {
            digitBuf[digitCount++] = remaining % 10;
            remaining /= 10;
        }
        while (remaining > 0);

        var slots = Math.Max(3, digitCount);
        var slotsLeft = DigitsLeft + 3 * _digitSlotWidth - slots * _digitSlotWidth;
        for (var i = 0; i < slots; i++)
        {
            var fromRight = slots - 1 - i;
            var d = fromRight < digitCount ? digitBuf[fromRight] : 0;
            var isLeadingZero = fromRight >= digitCount || speed == 0;
            var dim = stale || isLeadingZero;
            var color = dim ? TextDim : TextBright;
            DrawTextShadowed(canvas, Digits[d], slotsLeft + i * _digitSlotWidth, DigitBaseline,
                _digitFont, color);
        }

        // 单位与 kRPM
        var unit = string.IsNullOrEmpty(frame.SpeedUnit) ? "km/h" : frame.SpeedUnit.ToLowerInvariant();
        DrawTextShadowed(canvas, unit, UnitX, UnitBaseline, _unitFont, TextSub);
        var krpm = stale ? "0.0" : (frame.Rpm / 1000f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        DrawTextShadowed(canvas, $"{krpm} kRPM", UnitX, RpmBaseline, _rpmFont, TextSub);

        canvas.Restore();
    }

    private void DrawTextShadowed(SKCanvas canvas, string text, float x, float baseline, SKFont font, SKColor color)
    {
        canvas.DrawText(text, x + 1f, baseline + 1.5f, font, _shadowTextPaint);
        var paint = _subTextPaint;
        paint.Color = color;
        canvas.DrawText(text, x, baseline, font, paint);
    }

    private void EnsureStaticLayer(SKCanvas canvas, float backdropOpacity)
    {
        var clamped = Math.Clamp(backdropOpacity, 0f, 1f);
        var matrix = canvas.TotalMatrix;
        var sx = matrix.ScaleX;
        var sy = matrix.ScaleY;

        if (_staticLayer is not null &&
            MathF.Abs(clamped - _cachedBackdrop) < 0.005f &&
            MathF.Abs(sx - _cachedScaleX) < 0.001f &&
            MathF.Abs(sy - _cachedScaleY) < 0.001f)
            return;

        _staticLayer?.Dispose();
        _cachedBackdrop = clamped;
        _cachedScaleX = sx;
        _cachedScaleY = sy;

        var w = Math.Max(1, (int)Math.Ceiling(DesignWidth * sx));
        var h = Math.Max(1, (int)Math.Ceiling(DesignHeight * sy));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(sx, sy);

        DrawStaticLayer(c, clamped);
        _staticLayer = surface.Snapshot();
    }

    private void DrawStaticLayer(SKCanvas canvas, float opacity)
    {
        var alpha = (byte)Math.Clamp(opacity * 255f, 0f, 255f);

        // 1) 烟熏玻璃底板：纵向三段渐变。
        using (var bodyShader = SKShader.CreateLinearGradient(
                   new SKPoint(0, 17), new SKPoint(0, 120),
                   [
                       new SKColor(27, 32, 40, (byte)(135 * alpha / 255)),
                       new SKColor(43, 51, 62, (byte)(95 * alpha / 255)),
                       new SKColor(28, 37, 46, (byte)(115 * alpha / 255)),
                   ],
                   [0f, 0.55f, 1f], SKShaderTileMode.Clamp))
        {
            _fillPaint.Color = SKColors.White;
            _fillPaint.Shader = bodyShader;
            canvas.DrawPath(_shellPath, _fillPaint);
            _fillPaint.Shader = null;
        }

        // 2) 左侧曲面玻璃双叉反光高光（裁剪在壳体内）。
        canvas.Save();
        canvas.ClipPath(_shellPath, antialias: true);
        DrawReflectionBand(canvas,
            new SKPoint(52, 112), new SKPoint(35, 84), new SKPoint(43, 55), new SKPoint(78, 29),
            15f, [new SKColor(255, 255, 255, 0), new SKColor(255, 255, 255, 32), new SKColor(255, 255, 255, 16), new SKColor(255, 255, 255, 0)]);
        DrawReflectionBand(canvas,
            new SKPoint(86, 112), new SKPoint(68, 86), new SKPoint(74, 58), new SKPoint(106, 33),
            6.5f, [new SKColor(255, 255, 255, 0), new SKColor(255, 255, 255, 26), new SKColor(255, 255, 255, 10), new SKColor(255, 255, 255, 0)]);
        DrawReflectionBand(canvas,
            new SKPoint(126, 20), new SKPoint(210, 17), new SKPoint(310, 17), new SKPoint(420, 18),
            10f, [new SKColor(255, 255, 255, 10), new SKColor(255, 255, 255, 6), new SKColor(255, 255, 255, 0)]);
        canvas.Restore();

        // 3) 外轮廓细线 + 顶边亮银高光 + 右下淡青→淡红勾边。
        using (var borderPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f,
                   Color = new SKColor(255, 255, 255, (byte)(24 * alpha / 255)) })
        {
            canvas.DrawPath(_shellPath, borderPaint);
        }

        using (var topShader = SKShader.CreateLinearGradient(
                   new SKPoint(26, 45), new SKPoint(470, 17),
                   [new SKColor(255, 255, 255, 185), new SKColor(255, 255, 255, 120), new SKColor(255, 255, 255, 30), new SKColor(255, 255, 255, 0)],
                   [0f, 0.25f, 0.7f, 1f], SKShaderTileMode.Clamp))
        using (var topPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f, Shader = topShader, StrokeCap = SKStrokeCap.Round })
        using (var topPath = new SKPath())
        {
            topPath.MoveTo(36, 110);
            topPath.CubicTo(23, 96, 23, 52, 62, 28);
            topPath.CubicTo(78, 18, 98, 17, 124, 17);
            topPath.LineTo(430, 17);
            canvas.DrawPath(topPath, topPaint);
        }

        using (var rightShader = SKShader.CreateLinearGradient(
                   new SKPoint(424, 120), new SKPoint(558, 44),
                   [new SKColor(124, 232, 255, 105), new SKColor(170, 190, 220, 45), new SKColor(255, 90, 100, 65)],
                   [0f, 0.5f, 1f], SKShaderTileMode.Clamp))
        using (var rightPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Shader = rightShader })
        using (var rightPath = new SKPath())
        {
            rightPath.MoveTo(420, 119);
            rightPath.CubicTo(482, 122, 532, 115, 551, 96);
            rightPath.CubicTo(566, 82, 567, 62, 554, 48);
            canvas.DrawPath(rightPath, rightPaint);
        }

        // 4) 紧贴刻度槽上方的淡青灰内弧分隔线。
        using (var innerPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f,
                   Color = new SKColor(155, 200, 216, 86) })
        using (var innerPath = new SKPath())
        {
            innerPath.MoveTo(132, 99);
            innerPath.LineTo(400, 99);
            innerPath.ArcTo(new SKRect(ArcCenterX - 132, ArcCenterY - 49, ArcCenterX + 132, ArcCenterY + 49),
                90f, -70f, false);
            canvas.DrawPath(innerPath, innerPaint);
        }

        // 5) 左下 "SPEED" 水印与上方的渐隐横线。
        using (var lineShader = SKShader.CreateLinearGradient(
                   new SKPoint(44, 102), new SKPoint(102, 102),
                   [new SKColor(190, 215, 230, 62), new SKColor(190, 215, 230, 0)], null, SKShaderTileMode.Clamp))
        using (var linePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, Shader = lineShader })
        {
            canvas.DrawLine(44, 102, 102, 102, linePaint);
        }

        canvas.Save();
        canvas.Translate(44, 115);
        canvas.Skew(SkewX, 0);
        using (var watermarkPaint = new SKPaint { IsAntialias = true, Color = new SKColor(190, 215, 230, 58) })
            canvas.DrawText("SPEED", 0, 0, _watermarkFont, watermarkPaint);
        canvas.Restore();

        // 6) 主数字下方蓝光横线（中心青白，两侧电光蓝 → 透明，2px 核心 + 6px 柔光）。
        using (var glowShader = SKShader.CreateLinearGradient(
                   new SKPoint(163, 97), new SKPoint(357, 97),
                   [new SKColor(30, 144, 255, 0), new SKColor(30, 144, 255, 85), new SKColor(124, 232, 255, 120), new SKColor(30, 144, 255, 85), new SKColor(30, 144, 255, 0)],
                   [0f, 0.22f, 0.5f, 0.78f, 1f], SKShaderTileMode.Clamp))
        using (var glowPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 6f, Shader = glowShader })
            canvas.DrawLine(163, 97, 357, 97, glowPaint);

        using (var coreShader = SKShader.CreateLinearGradient(
                   new SKPoint(163, 97), new SKPoint(357, 97),
                   [new SKColor(30, 144, 255, 0), new SKColor(30, 144, 255, 235), new SKColor(124, 232, 255, 255), new SKColor(30, 144, 255, 235), new SKColor(30, 144, 255, 0)],
                   [0f, 0.22f, 0.5f, 0.78f, 1f], SKShaderTileMode.Clamp))
        using (var corePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, Shader = coreShader })
            canvas.DrawLine(163, 97, 357, 97, corePaint);

        // 7) 32 格未点亮底槽（红线区暗红阶梯预警带）。
        for (var i = 0; i < SegmentCount; i++)
        {
            SKColor idleColor;
            if (i >= RedlineStart)
            {
                var a = (byte)(65 + (i - RedlineStart) * 6);
                idleColor = new SKColor(224, 72, 82, a);
            }
            else
            {
                idleColor = new SKColor(127, 168, 200, (byte)(30 + i % 6 * 2));
            }

            _fillPaint.Color = idleColor;
            canvas.DrawPath(_segments[i], _fillPaint);
        }
    }

    private void DrawReflectionBand(SKCanvas canvas, SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, float width,
        SKColor[] colors)
    {
        using var shader = SKShader.CreateLinearGradient(p0, p3, colors, null, SKShaderTileMode.Clamp);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = width,
            Shader = shader,
            StrokeCap = SKStrokeCap.Round,
        };
        using var path = new SKPath();
        path.MoveTo(p0);
        path.CubicTo(p1, p2, p3);
        canvas.DrawPath(path, paint);
    }

    private void BuildSegmentsAndPalette()
    {
        // 颜色 LUT（按格中心 t 取四段渐变）
        for (var i = 0; i < SegmentCount; i++)
            _segmentColors[i] = SamplePalette((i + 0.5f) / SegmentCount);

        // 直轨 22 格：前倾平行四边形。
        for (var i = 0; i < StraightCount; i++)
        {
            var x = StraightStartX + i * StraightStep;
            var p0 = new SKPoint(x, StraightBottomY);
            var p1 = new SKPoint(x + StraightWidth, StraightBottomY);
            var p2 = new SKPoint(x + StraightWidth + StraightTopShift, StraightTopY);
            var p3 = new SKPoint(x + StraightTopShift, StraightTopY);
            _segments[i] = BuildPolygon([p0, p1, p2, p3]);
        }

        // 弧轨 10 格：沿椭圆弧长按 7.5 → 36 px 二次渐宽，外缘贴外弧、内缘贴内弧。
        var weights = new float[SegmentCount - StraightCount];
        var totalWeight = 0f;
        for (var k = 0; k < weights.Length; k++)
        {
            var u = (k + 0.5f) / weights.Length;
            weights[k] = 7.5f + 28.5f * u * u;
            totalWeight += weights[k];
        }

        var arcLength = BuildArcAngleTable(out var angles, out var cumulative);
        var gap = 2.8f; // 弧轨格间留出扇形分缝
        var available = MathF.Max(1f, arcLength - gap * (weights.Length - 1));
        var widthScale = available / totalWeight;

        var innerRx = ArcOuterRx - ArcThickness;
        var innerRy = ArcOuterRy - ArcThickness;
        var arcEndAngles = new float[weights.Length];
        var pos = 0f;
        for (var k = 0; k < weights.Length; k++)
        {
            var cellWidth = weights[k] * widthScale;
            var startLen = pos;
            var endLen = pos + cellWidth;
            pos = endLen + gap;

            var a0 = AngleAtLength(startLen, angles, cumulative) * MathF.PI / 180f;
            var a1 = AngleAtLength(endLen, angles, cumulative) * MathF.PI / 180f;
            arcEndAngles[k] = a1;
            var outer0 = EllipsePoint(ArcOuterRx, ArcOuterRy, a0);
            var outer1 = EllipsePoint(ArcOuterRx, ArcOuterRy, a1);
            var inner1 = EllipsePoint(innerRx, innerRy, a1);
            var inner0 = EllipsePoint(innerRx, innerRy, a0);
            _segments[StraightCount + k] = BuildPolygon([outer0, outer1, inner1, inner0]);
        }

        // 预计算 33 个外扩裁剪路径：沿轨道法线内外各外扩 14px，左侧起点同步外扩 14px，右侧止于当前活动梯形边缘；
        // 满格（n == SegmentCount）覆盖全画布，确保顶部红线末端外发光晕不被硬边缘切除。
        _glowClips[0] = new SKPath();
        for (var n = 1; n < SegmentCount; n++)
        {
            _glowClips[n] = BuildGlowClip(n, innerRx, innerRy, arcEndAngles);
        }

        var fullClip = new SKPath { FillType = SKPathFillType.Winding };
        fullClip.AddRect(new SKRect(0f, 0f, DesignWidth, DesignHeight));
        _glowClips[SegmentCount] = fullClip;
    }

    private static SKPath BuildGlowClip(int activeCount, float innerRx, float innerRy, float[] arcEndAngles)
    {
        var leftBot = new SKPoint(StraightStartX - GlowPad, StraightBottomY + GlowPad);
        var leftTop = new SKPoint(StraightStartX + StraightTopShift - GlowPad, StraightTopY - GlowPad);

        if (activeCount <= StraightCount)
        {
            var xEnd = StraightStartX + (activeCount - 1) * StraightStep + StraightWidth;
            var rightBot = new SKPoint(xEnd - StraightTopShift, StraightBottomY + GlowPad);
            var rightTop = new SKPoint(xEnd + 2f * StraightTopShift, StraightTopY - GlowPad);
            return BuildPolygon([leftBot, rightBot, rightTop, leftTop]);
        }

        var k = activeCount - 1 - StraightCount;
        var startRad = ArcStartDeg * MathF.PI / 180f;
        var endRad = arcEndAngles[k];
        var steps = Math.Max(4, (k + 1) * 4);

        var pts = new List<SKPoint>(steps * 2 + 8)
        {
            leftBot,
            new(ArcCenterX, StraightBottomY + GlowPad),
        };

        for (var s = 1; s <= steps; s++)
        {
            var rad = startRad + (endRad - startRad) * s / steps;
            var outer = EllipsePoint(ArcOuterRx, ArcOuterRy, rad);
            var normal = EllipseOutwardNormal(ArcOuterRx, ArcOuterRy, rad);
            pts.Add(OffsetPoint(outer, normal, GlowPad));
        }

        // 右侧严格止于当前活动弧格的梯形边缘（外扩端 → 外缘 → 内缘 → 内扩端）。
        pts.Add(EllipsePoint(ArcOuterRx, ArcOuterRy, endRad));
        pts.Add(EllipsePoint(innerRx, innerRy, endRad));
        pts.Add(OffsetPoint(EllipsePoint(innerRx, innerRy, endRad), EllipseOutwardNormal(innerRx, innerRy, endRad), -GlowPad));

        for (var s = steps - 1; s >= 1; s--)
        {
            var rad = startRad + (endRad - startRad) * s / steps;
            var inner = EllipsePoint(innerRx, innerRy, rad);
            var normal = EllipseOutwardNormal(innerRx, innerRy, rad);
            pts.Add(OffsetPoint(inner, normal, -GlowPad));
        }

        pts.Add(new SKPoint(ArcCenterX, StraightTopY - GlowPad));
        pts.Add(leftTop);
        return BuildPolygon(pts.ToArray());
    }

    private static SKPoint EllipsePoint(float rx, float ry, float rad) =>
        new(ArcCenterX + rx * MathF.Cos(rad), ArcCenterY + ry * MathF.Sin(rad));

    private static SKPoint EllipseOutwardNormal(float rx, float ry, float rad)
    {
        var nx = ry * MathF.Cos(rad);
        var ny = rx * MathF.Sin(rad);
        var len = MathF.Sqrt(nx * nx + ny * ny);
        return len > 1e-5f ? new SKPoint(nx / len, ny / len) : new SKPoint(0f, 1f);
    }

    private static SKPoint OffsetPoint(SKPoint pt, SKPoint dir, float dist) =>
        new(pt.X + dir.X * dist, pt.Y + dir.Y * dist);

    private static SKPath BuildPolygon(SKPoint[] points)
    {
        // 统一成负面积（与直轨一致）方向，保证 Winding 裁剪的并集正确。
        var area2 = 0f;
        for (var i = 0; i < points.Length; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Length];
            area2 += a.X * b.Y - b.X * a.Y;
        }

        var ordered = area2 > 0 ? points.Reverse().ToArray() : points;
        var path = new SKPath { FillType = SKPathFillType.Winding };
        path.AddPoly(ordered, close: true);
        return path;
    }

    private static float BuildArcAngleTable(out float[] angles, out float[] cumulative)
    {
        // 从 ArcStartDeg 到 ArcEndDeg 采样，按椭圆弧长建立「弧长 → 角度」反查表。
        var samples = 256;
        angles = new float[samples + 1];
        cumulative = new float[samples + 1];
        var prev = new SKPoint(
            ArcCenterX + ArcOuterRx * MathF.Cos(ArcStartDeg * MathF.PI / 180f),
            ArcCenterY + ArcOuterRy * MathF.Sin(ArcStartDeg * MathF.PI / 180f));

        for (var i = 0; i <= samples; i++)
        {
            var deg = ArcStartDeg + (ArcEndDeg - ArcStartDeg) * i / samples;
            angles[i] = deg;
            var point = new SKPoint(
                ArcCenterX + ArcOuterRx * MathF.Cos(deg * MathF.PI / 180f),
                ArcCenterY + ArcOuterRy * MathF.Sin(deg * MathF.PI / 180f));
            if (i > 0) cumulative[i] = cumulative[i - 1] + SKPoint.Distance(prev, point);
            prev = point;
        }

        return cumulative[samples];
    }

    private static float AngleAtLength(float target, float[] angles, float[] cumulative)
    {
        for (var i = 1; i < cumulative.Length; i++)
        {
            if (cumulative[i] < target) continue;
            var span = cumulative[i] - cumulative[i - 1];
            var f = span <= 0.0001f ? 0f : (target - cumulative[i - 1]) / span;
            return angles[i - 1] + (angles[i] - angles[i - 1]) * f;
        }

        return angles[^1];
    }

    private static SKColor SamplePalette(float t)
    {
        if (t <= Palette[0].T) return Palette[0].Color;
        for (var i = 1; i < Palette.Length; i++)
        {
            if (t > Palette[i].T) continue;
            var a = Palette[i - 1];
            var b = Palette[i];
            var f = (t - a.T) / (b.T - a.T);
            return new SKColor(
                (byte)MathF.Round(a.Color.Red + (b.Color.Red - a.Color.Red) * f),
                (byte)MathF.Round(a.Color.Green + (b.Color.Green - a.Color.Green) * f),
                (byte)MathF.Round(a.Color.Blue + (b.Color.Blue - a.Color.Blue) * f),
                (byte)MathF.Round(a.Color.Alpha + (b.Color.Alpha - a.Color.Alpha) * f));
        }

        return Palette[^1].Color;
    }

    private SKImage? BakeLitGlowLayer()
    {
        using var surface = SKSurface.Create(new SKImageInfo((int)DesignWidth, (int)DesignHeight,
            SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return null;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);

        using var blurFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5.5f);
        using var glowPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            MaskFilter = blurFilter,
        };
        for (var i = 0; i < SegmentCount; i++)
        {
            glowPaint.Color = _segmentColors[i].WithAlpha(155);
            c.DrawPath(_segments[i], glowPaint);
        }

        return surface.Snapshot();
    }

    private static SKPath BuildShellPath()
    {
        var p = new SKPath();
        p.MoveTo(36, 120);
        // 左肩大半径圆弧 → 平直顶边
        p.CubicTo(21, 101, 22, 50, 62, 27);
        p.CubicTo(76, 18, 96, 17, 120, 17);
        p.LineTo(430, 17);
        // 右侧上收尾翼（外弧）→ 底部回勾
        p.CubicTo(482, 17, 531, 22, 555, 44);
        p.CubicTo(571, 59, 567, 87, 548, 102);
        p.CubicTo(518, 125, 468, 120, 416, 120);
        p.LineTo(36, 120);
        p.Close();
        return p;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _staticLayer?.Dispose();
        _staticLayer = null;
        _litGlowLayer?.Dispose();
        _litGlowLayer = null;
        _shellPath.Dispose();
        foreach (var p in _segments) p?.Dispose();
        foreach (var p in _glowClips) p?.Dispose();
        _fillPaint.Dispose();
        _strokePaint.Dispose();
        _subTextPaint.Dispose();
        _shadowTextPaint.Dispose();
        _dividerPaint.Dispose();
        _imagePaint.Dispose();
        _staleLayerPaint.Dispose();
        _gearFont.Dispose();
        _digitFont.Dispose();
        _unitFont.Dispose();
        _rpmFont.Dispose();
        _watermarkFont.Dispose();
    }
}
