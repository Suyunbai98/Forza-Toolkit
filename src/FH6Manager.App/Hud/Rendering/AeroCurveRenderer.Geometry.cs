using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

public sealed partial class AeroCurveRenderer
{
    private static SKPath CreateTranslatedPath(SKPath source, float dx, float dy)
    {
        var copy = new SKPath(source);
        copy.Transform(SKMatrix.CreateTranslation(dx, dy));
        return copy;
    }

    private const float StraightShadowDx = 1.00f;
    private const float StraightShadowDy = 4.40f;
    private const float Transition25ShadowDx = 0.90f;
    private const float Transition25ShadowDy = 4.60f;

    private static void BuildAnchorSegment(out SKPath segment, out SKPath shadow)
    {
        var p0 = new SKPoint(AnchorX, StraightBottomY);
        var p1 = new SKPoint(AnchorX + StraightWidth, StraightBottomY);
        var p2 = new SKPoint(AnchorX + StraightWidth + StraightTopShift, StraightTopY);
        var p3 = new SKPoint(AnchorX + StraightTopShift, StraightTopY);
        segment = BuildPolygon([p0, p1, p2, p3]);
        shadow = CreateTranslatedPath(segment, StraightShadowDx, StraightShadowDy);
    }

    private void BuildSegmentsAndPalette()
    {
        for (var i = 0; i < SegmentCount; i++)
            _segmentColors[i] = SamplePalette(i);

        var segTopAnchors = new SKPoint[SegmentCount];
        var segBotAnchors = new SKPoint[SegmentCount];

        // 1) 直轨 25 格 (#1..#25)：#1..#24 统一 ~33.75° 激进前倾平行四边形，#25 柔和缓转 ~26.6° 过渡衔接 #26 (17.5°) 与 #27 (-1.6°)
        for (var i = 0; i < StraightCount; i++)
        {
            SKPoint p0, p1, p2, p3;
            float shadowDx, shadowDy;
            if (i < StraightCount - 1)
            {
                var x = StraightStartX + i * StraightStep;
                p0 = new SKPoint(x, StraightBottomY);
                p1 = new SKPoint(x + StraightWidth, StraightBottomY);
                p2 = new SKPoint(x + StraightWidth + StraightTopShift, StraightTopY);
                p3 = new SKPoint(x + StraightTopShift, StraightTopY);
                shadowDx = StraightShadowDx;
                shadowDy = StraightShadowDy;
            }
            else
            {
                // #25 过渡格：中心倾角 ~26.6°（左沿 27.7°、右沿 25.5°），顶/底间距与 #24、#26 顺滑衔接且投影零碰撞
                p0 = new SKPoint(388.85f, StraightBottomY);
                p1 = new SKPoint(395.30f, StraightBottomY);
                p2 = new SKPoint(400.25f, StraightTopY);
                p3 = new SKPoint(394.30f, StraightTopY);
                shadowDx = Transition25ShadowDx;
                shadowDy = Transition25ShadowDy;
            }

            _segments[i] = BuildPolygon([p0, p1, p2, p3]);

            // 内缩 ~0.42px 的真正内嵌顶部+左侧深色倒角线（绝不向外凸刺或溢出间隙！）
            var b0 = new SKPoint(p0.X + 0.42f, p0.Y - 0.35f);
            var b3 = new SKPoint(p3.X + 0.42f, p3.Y + 0.44f);
            var b2 = new SKPoint(p2.X - 0.45f, p2.Y + 0.44f);
            _segmentBevels[i] = BuildOpenPolyline([b0, b3, b2]);

            segTopAnchors[i] = new SKPoint((p2.X + p3.X) * 0.5f, StraightTopY);
            segBotAnchors[i] = new SKPoint((p0.X + p1.X) * 0.5f, StraightBottomY);

            _staticShadows[i] = CreateTranslatedPath(_segments[i], shadowDx, shadowDy);
        }

        // 2) 右侧外扩扇形尾翼 13 格 (#26..#38)：
        //    k=0..1 (#26..#27) 竖直起弯格（平移副本薄荷青投影）
        //    k=2..3 (#28..#29) 原味零投影（严格留空！）
        //    k=4..5 (#30..#31) 宽弯刃（完整叶片左下平移副本薄荷海青投影）
        //    k=6..7 (#32..#33) 2 片宽阔扁平冷石板青中翼刃（零投影）
        //    k=8..12 (#34..#38) 5 片宽阔扁平半透绯红顶翼刃（零投影、顶部水平齐切）
        BuildBezierArcTable(InnerP0, InnerP1, InnerP2, InnerP3, out var innerTs, out var innerCum);
        BuildBezierArcTable(OuterP0, OuterP1, OuterP2, OuterP3, out var outerTs, out var outerCum);
        var innerTotalLen = innerCum[^1];
        var outerTotalLen = outerCum[^1];

        // 精细调校权重：#32..#38 更扁平紧凑、间隙清透均匀，贴合白斑马线实机尾翼比例
        float[] innerWeights = [5.6f, 5.6f, 5.7f, 5.8f, 6.0f, 6.2f, 6.5f, 6.7f, 6.8f, 7.0f, 7.2f, 7.4f, 7.6f];
        float[] innerGaps    = [4.6f, 4.5f, 4.4f, 4.3f, 4.2f, 4.0f, 3.4f, 3.1f, 2.9f, 2.8f, 2.7f, 2.7f];

        float[] outerWeights = [6.3f, 6.8f, 7.4f, 8.0f, 8.6f, 9.2f, 9.6f, 9.9f, 10.1f, 10.3f, 10.5f, 10.7f, 11.0f];
        float[] outerGaps    = [4.8f, 4.7f, 4.6f, 4.5f, 4.4f, 4.3f, 3.8f, 3.5f,  3.2f,  3.1f,  3.0f,  3.0f];

        var totalIn = innerWeights.Sum() + innerGaps.Sum();
        var totalOut = outerWeights.Sum() + outerGaps.Sum();

        var wingClipTIn = new float[WingCount];
        var wingClipTOut = new float[WingCount];
        var accIn = 0f;
        var accOut = 0f;

        // 弯肘 #26..#31 (k=0..5) 2.5D 错位平移投影偏移（#28..#29 为 null 原味留空，#30..#31 完整弯刃清晰左下错位且与相邻格零碰撞）
        SKPoint?[] wingShadowOffsets =
        [
            new SKPoint( 0.75f, 4.80f), // k=0 (#26): 渐转竖直，轻度右下错位
            new SKPoint( 0.20f, 4.90f), // k=1 (#27): 竖直下垂，微向右错位
            null,                       // k=2 (#28): 原味零投影
            null,                       // k=3 (#29): 原味零投影
            new SKPoint(-0.75f, 4.55f), // k=4 (#30): 宽弯刃清晰左下错位平移（与 #29 严密留白无碰撞）
            new SKPoint(-0.25f, 4.25f), // k=5 (#31): 宽弯刃清晰左下错位平移（与 #30 及 #30 投影严密留白无碰撞）
        ];

        for (var k = 0; k < WingCount; k++)
        {
            var inS0 = accIn / totalIn * innerTotalLen;
            var inS1 = (accIn + innerWeights[k]) / totalIn * innerTotalLen;
            var outS0 = accOut / totalOut * outerTotalLen;
            var outS1 = (accOut + outerWeights[k]) / totalOut * outerTotalLen;

            var tIn0 = BezierTAtLength(inS0, innerTs, innerCum);
            var tIn1 = BezierTAtLength(inS1, innerTs, innerCum);
            var tOut0 = BezierTAtLength(outS0, outerTs, outerCum);
            var tOut1 = BezierTAtLength(outS1, outerTs, outerCum);

            var inClipS = k < WingCount - 1 ? (accIn + innerWeights[k] + innerGaps[k] * 0.52f) / totalIn * innerTotalLen : innerTotalLen;
            var outClipS = k < WingCount - 1 ? (accOut + outerWeights[k] + outerGaps[k] * 0.52f) / totalOut * outerTotalLen : outerTotalLen;
            wingClipTIn[k] = BezierTAtLength(inClipS, innerTs, innerCum);
            wingClipTOut[k] = BezierTAtLength(outClipS, outerTs, outerCum);

            var in0 = EvalCubic(InnerP0, InnerP1, InnerP2, InnerP3, tIn0);
            var inM = EvalCubic(InnerP0, InnerP1, InnerP2, InnerP3, (tIn0 + tIn1) * 0.5f);
            var in1 = EvalCubic(InnerP0, InnerP1, InnerP2, InnerP3, tIn1);

            var out0 = EvalCubic(OuterP0, OuterP1, OuterP2, OuterP3, tOut0);
            var outM = EvalCubic(OuterP0, OuterP1, OuterP2, OuterP3, (tOut0 + tOut1) * 0.5f);
            var out1 = EvalCubic(OuterP0, OuterP1, OuterP2, OuterP3, tOut1);

            var idx = StraightCount + k;
            _segments[idx] = BuildPolygon([out0, outM, out1, in1, inM, in0]);

            // 沿叶片中心微内缩 0.42px 构建真正内嵌式前缘 + 内弧顶沿深色倒角线
            var center = new SKPoint((inM.X + outM.X) * 0.5f, (inM.Y + outM.Y) * 0.5f);
            var bOut0 = PullToward(out0, center, 0.42f);
            var bIn0 = PullToward(in0, center, 0.42f);
            var bInM = PullToward(inM, center, 0.42f);
            var bIn1 = PullToward(in1, center, 0.42f);
            _segmentBevels[idx] = BuildOpenPolyline([bOut0, bIn0, bInM, bIn1]);

            segTopAnchors[idx] = inM;
            segBotAnchors[idx] = outM;

            if (idx < ShadowCutoffCount && wingShadowOffsets[k] is SKPoint offset)
                _staticShadows[idx] = CreateTranslatedPath(_segments[idx], offset.X, offset.Y);

            accIn += innerWeights[k];
            accOut += outerWeights[k];
            if (k < WingCount - 1)
            {
                accIn += innerGaps[k];
                accOut += outerGaps[k];
            }
        }

        // 3) 预烘焙每格顶部细腻镜面高光 + 饱满主体渐变着色器（零每帧堆分配）
        for (var i = 0; i < SegmentCount; i++)
        {
            var baseCol = _segmentColors[i];
            _segmentShaders[i] = CreateSegmentSheenShader(segTopAnchors[i], segBotAnchors[i], baseCol);
            if (i >= RedlineStart)
                _blinkRedShaders[i] = CreateSegmentSheenShader(segTopAnchors[i], segBotAnchors[i], RedlineBlinkBar);
        }

        // 4) 预计算 39 个发光裁剪路径（0..38）
        _glowClips[0] = new SKPath();
        for (var n = 1; n < SegmentCount; n++)
            _glowClips[n] = BuildGlowClip(n, wingClipTIn, wingClipTOut);

        var fullClip = new SKPath { FillType = SKPathFillType.Winding };
        fullClip.AddRect(new SKRect(0f, 0f, DesignWidth, DesignHeight));
        _glowClips[SegmentCount] = fullClip;
    }

    private static SKPoint NormalizeVector(float dx, float dy)
    {
        var len = MathF.Sqrt(dx * dx + dy * dy);
        return len < 1e-5f ? new SKPoint(0f, 1f) : new SKPoint(dx / len, dy / len);
    }

    private static SKPoint PullToward(SKPoint p, SKPoint target, float dist)
    {
        var d = NormalizeVector(target.X - p.X, target.Y - p.Y);
        return new SKPoint(p.X + d.X * dist, p.Y + d.Y * dist);
    }

    private static SKShader CreateSegmentSheenShader(SKPoint topAnchor, SKPoint bottomAnchor, SKColor c)
    {
        // 顶部细腻高光 → 饱满高饱和色体 → 底沿微敛立体压暗
        var bevel = new SKColor(
            (byte)Math.Min(255, c.Red + (255 - c.Red) * 0.44f),
            (byte)Math.Min(255, c.Green + (255 - c.Green) * 0.44f),
            (byte)Math.Min(255, c.Blue + (255 - c.Blue) * 0.40f),
            c.Alpha);
        var shoulder = new SKColor(
            (byte)Math.Min(255, c.Red + 14),
            (byte)Math.Min(255, c.Green + 14),
            (byte)Math.Min(255, c.Blue + 12),
            c.Alpha);
        var lo = new SKColor(
            (byte)(c.Red * 0.87f),
            (byte)(c.Green * 0.87f),
            (byte)(c.Blue * 0.91f),
            c.Alpha);
        return SKShader.CreateLinearGradient(
            topAnchor,
            bottomAnchor,
            [bevel, shoulder, c, lo],
            [0f, 0.12f, 0.24f, 1f],
            SKShaderTileMode.Clamp);
    }

    private static SKPath BuildGlowClip(int activeCount, float[] wingEndTIn, float[] wingEndTOut)
    {
        const float slantSlope = StraightTopShift / (StraightBottomY - StraightTopY);
        var leftBot = new SKPoint(StraightStartX - GlowPad * 0.45f, StraightBottomY + GlowPad);
        var leftTop = new SKPoint(StraightStartX + StraightTopShift - GlowPad * 0.45f, StraightTopY - GlowPad);

        if (activeCount <= StraightCount)
        {
            var xEnd = activeCount == StraightCount
                ? 397.75f
                : StraightStartX + (activeCount - 1) * StraightStep + StraightWidth + (StraightStep - StraightWidth) * 0.50f;
            var slope = activeCount == StraightCount ? 0.45f : slantSlope;
            var rightBot = new SKPoint(xEnd - GlowPad * slope, StraightBottomY + GlowPad);
            var rightTop = new SKPoint(xEnd + (StraightBottomY - StraightTopY + GlowPad) * slope, StraightTopY - GlowPad);
            return BuildPolygon([leftBot, rightBot, rightTop, leftTop]);
        }

        var k = activeCount - 1 - StraightCount;
        var endTOut = wingEndTOut[k];
        var endTIn = wingEndTIn[k];
        var steps = Math.Max(6, (k + 1) * 4);

        var pts = new List<SKPoint>(steps * 2 + 10)
        {
            leftBot,
            new(OuterP0.X, StraightBottomY + GlowPad),
        };

        for (var s = 1; s <= steps; s++)
        {
            var t = endTOut * s / steps;
            var pt = EvalCubic(OuterP0, OuterP1, OuterP2, OuterP3, t);
            var n = CubicOutwardNormal(OuterP0, OuterP1, OuterP2, OuterP3, t, outwardRight: true);
            pts.Add(new SKPoint(pt.X + n.X * GlowPad, pt.Y + n.Y * GlowPad));
        }

        var tipOut = EvalCubic(OuterP0, OuterP1, OuterP2, OuterP3, endTOut);
        var tipIn = EvalCubic(InnerP0, InnerP1, InnerP2, InnerP3, endTIn);
        var tipInNorm = CubicOutwardNormal(InnerP0, InnerP1, InnerP2, InnerP3, endTIn, outwardRight: false);
        pts.Add(tipOut);
        pts.Add(tipIn);
        pts.Add(new SKPoint(tipIn.X + tipInNorm.X * GlowPad, tipIn.Y + tipInNorm.Y * GlowPad));

        for (var s = steps - 1; s >= 1; s--)
        {
            var t = endTIn * s / steps;
            var pt = EvalCubic(InnerP0, InnerP1, InnerP2, InnerP3, t);
            var n = CubicOutwardNormal(InnerP0, InnerP1, InnerP2, InnerP3, t, outwardRight: false);
            pts.Add(new SKPoint(pt.X + n.X * GlowPad, pt.Y + n.Y * GlowPad));
        }

        pts.Add(new SKPoint(InnerP0.X, StraightTopY - GlowPad));
        pts.Add(leftTop);
        return BuildPolygon(pts.ToArray());
    }

    private SKImage? BakeLitGlowLayer()
    {
        var w = (int)MathF.Ceiling(DesignWidth * GlowBakeScale);
        var h = (int)MathF.Ceiling(DesignHeight * GlowBakeScale);
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return null;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(GlowBakeScale, GlowBakeScale);

        // 硬裁剪整个预烘焙发光层至第 27 格边界，绝不渗染 #28..#38（保全 #28..#29 原味零影与 #30..#31 锐利薄荷青投影）
        c.Save();
        c.ClipPath(_glowClips[27], antialias: true);

        // 1) 极克制清澈的 LED 环境微光（仅 #1..#27，不糊脏锐利 2.5D 平移投影，白斑马线清透、暗背景电光十足）
        using (var wideBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.6f))
        using (var widePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, MaskFilter = wideBlur })
        {
            for (var i = 0; i < 27; i++)
            {
                var fade = i < 24 ? 1f : (27 - i) / 3f;
                widePaint.Color = _segmentColors[i].WithAlpha(ScaleAlpha(14, fade));
                c.DrawPath(_segments[i], widePaint);
            }
        }

        // 2) 紧贴格缘的克制 LED 微光环（仅 #1..#27，#28..#29 与 #30..#38 严格零发光晕云）
        using (var tightBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.05f))
        using (var tightPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, MaskFilter = tightBlur })
        {
            for (var i = 0; i < 27; i++)
            {
                var fade = i < 25 ? 1f : (27 - i) / 2f;
                tightPaint.Color = _segmentColors[i].WithAlpha(ScaleAlpha(26, fade));
                c.DrawPath(_segments[i], tightPaint);
            }
        }

        c.Restore();

        return surface.Snapshot();
    }

    private static SKPath BuildTopArchPath(float inset)
    {
        var p = new SKPath();
        if (inset <= 0.01f)
        {
            p.MoveTo(22f, 88f);
            p.CubicTo(37f, 44f, 108f, 14.8f, 206f, 14.8f);
            p.LineTo(474f, 14.8f);
        }
        else
        {
            var k = inset / 4.2f;
            p.MoveTo(22f + 4.0f * k, 88f + 1.4f * k);
            p.CubicTo(37f + 3.5f * k, 44f + 3.2f * k, 108f + 1.5f * k, 14.8f + inset, 206f, 14.8f + inset);
            p.LineTo(474f - 16f * k, 14.8f + inset);
        }

        return p;
    }

    private static SKPath BuildCanopyPath()
    {
        var p = new SKPath();
        p.MoveTo(20f, 90f);
        p.CubicTo(36f, 44f, 108f, 14.8f, 206f, 14.8f);
        p.LineTo(492f, 14.8f);
        p.LineTo(492f, 36f);
        p.CubicTo(474f, 64f, 446f, 75f, 396f, 75f);
        p.LineTo(120f, 75f);
        p.LineTo(20f, 90f);
        p.Close();
        return p;
    }

    private static SKPath BuildWingTrackInteriorPath()
    {
        // 严格贴合 #26..#38 转速条内/外样条边界（InnerP0..InnerP3 与 OuterP3..OuterP0），
        // 顶部严齐 y=34.5 水平切线、外侧严禁溢出至条外玻璃边距
        var p = new SKPath();
        p.MoveTo(InnerP0);
        p.CubicTo(InnerP1, InnerP2, InnerP3);
        p.LineTo(OuterP3);
        p.CubicTo(OuterP2, OuterP1, OuterP0);
        p.Close();
        return p;
    }

    private static SKPath BuildLeftInnerSCurvePath()
    {
        var p = new SKPath();
        p.MoveTo(118f, 80.0f);
        p.CubicTo(146f, 79.2f, 152f, 65.2f, 186f, 65.2f);
        p.LineTo(218f, 65.2f);
        return p;
    }

    private static SKPath BuildInnerSeparatorPath(float yOffset)
    {
        var p = new SKPath();
        p.MoveTo(148f + yOffset * 5f, 74.2f + yOffset);
        p.LineTo(404f, 74.2f + yOffset);
        p.CubicTo(
            458f + yOffset * 0.45f, 74.2f + yOffset,
            498f + yOffset * 0.85f, 64.0f + yOffset * 0.72f,
            525f + yOffset * 1.05f, 32.5f + yOffset * 0.45f);
        return p;
    }

    private static SKPath BuildOuterBevelPath()
    {
        var p = new SKPath();
        p.MoveTo(294f, 105.0f);
        p.LineTo(424f, 105.0f);
        p.CubicTo(509f, 105.0f, 575f, 90.0f, 609.5f, 32.0f);
        return p;
    }

    private static SKPath BuildOuterRedEchoPath()
    {
        var p = new SKPath();
        p.MoveTo(358f, 110.2f);
        p.LineTo(428f, 110.2f);
        p.CubicTo(513f, 110.2f, 579f, 94.5f, 613.5f, 42.0f);
        return p;
    }

    private static SKPoint EvalCubic(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, float t)
    {
        var u = 1f - t;
        var uu = u * u;
        var tt = t * t;
        var uuu = uu * u;
        var ttt = tt * t;
        return new SKPoint(
            uuu * p0.X + 3f * uu * t * p1.X + 3f * u * tt * p2.X + ttt * p3.X,
            uuu * p0.Y + 3f * uu * t * p1.Y + 3f * u * tt * p2.Y + ttt * p3.Y);
    }

    private static SKPoint CubicOutwardNormal(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3, float t, bool outwardRight)
    {
        var u = 1f - t;
        var dx = 3f * u * u * (p1.X - p0.X) + 6f * u * t * (p2.X - p1.X) + 3f * t * t * (p3.X - p2.X);
        var dy = 3f * u * u * (p1.Y - p0.Y) + 6f * u * t * (p2.Y - p1.Y) + 3f * t * t * (p3.Y - p2.Y);
        var len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1e-5f) return outwardRight ? new SKPoint(0, 1) : new SKPoint(0, -1);
        return outwardRight
            ? new SKPoint(-dy / len, dx / len)
            : new SKPoint(dy / len, -dx / len);
    }

    private static void BuildBezierArcTable(SKPoint p0, SKPoint p1, SKPoint p2, SKPoint p3,
        out float[] ts, out float[] cumulative)
    {
        const int samples = 256;
        ts = new float[samples + 1];
        cumulative = new float[samples + 1];
        var prev = p0;
        for (var i = 0; i <= samples; i++)
        {
            var t = i / (float)samples;
            ts[i] = t;
            var pt = EvalCubic(p0, p1, p2, p3, t);
            if (i > 0) cumulative[i] = cumulative[i - 1] + SKPoint.Distance(prev, pt);
            prev = pt;
        }
    }

    private static float BezierTAtLength(float target, float[] ts, float[] cumulative)
    {
        if (target <= 0f) return 0f;
        if (target >= cumulative[^1]) return 1f;
        for (var i = 1; i < cumulative.Length; i++)
        {
            if (cumulative[i] < target) continue;
            var span = cumulative[i] - cumulative[i - 1];
            var f = span <= 1e-5f ? 0f : (target - cumulative[i - 1]) / span;
            return ts[i - 1] + (ts[i] - ts[i - 1]) * f;
        }

        return 1f;
    }

    private static SKColor SamplePalette(int index)
    {
        if (index <= ColorStops[0].Index) return ColorStops[0].Color;
        for (var i = 1; i < ColorStops.Length; i++)
        {
            if (index > ColorStops[i].Index) continue;
            var a = ColorStops[i - 1];
            var b = ColorStops[i];
            var f = (index - a.Index) / (float)(b.Index - a.Index);
            return new SKColor(
                (byte)MathF.Round(a.Color.Red + (b.Color.Red - a.Color.Red) * f),
                (byte)MathF.Round(a.Color.Green + (b.Color.Green - a.Color.Green) * f),
                (byte)MathF.Round(a.Color.Blue + (b.Color.Blue - a.Color.Blue) * f),
                (byte)MathF.Round(a.Color.Alpha + (b.Color.Alpha - a.Color.Alpha) * f));
        }

        return ColorStops[^1].Color;
    }

    private static SKPath BuildPolygon(SKPoint[] points)
    {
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

    private static SKPath BuildOpenPolyline(SKPoint[] points)
    {
        var path = new SKPath();
        if (points.Length == 0) return path;
        path.MoveTo(points[0]);
        for (var i = 1; i < points.Length; i++)
            path.LineTo(points[i]);
        return path;
    }

}
