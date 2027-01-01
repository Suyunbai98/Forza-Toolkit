using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

public sealed partial class AeroCurveRenderer
{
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
        _staticLayer = null;

        var w = Math.Max(1, (int)Math.Ceiling(DesignWidth * sx));
        var h = Math.Max(1, (int)Math.Ceiling(DesignHeight * sy));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return;
        _cachedBackdrop = clamped;
        _cachedScaleX = sx;
        _cachedScaleY = sy;
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(sx, sy);

        DrawStaticLayer(c, clamped);
        _staticLayer = surface.Snapshot();
    }

    private void DrawStaticLayer(SKCanvas canvas, float opacity)
    {
        // 1) 超清透实机挡风玻璃舱罩 + 仅限右侧弯翼的超轻银青玻璃纱（彻底移除直轨厚重深色底槽！）
        if (opacity > 0.005f)
        {
            DrawSmokedCanopyGlass(canvas, opacity);
            DrawWingGlassVeil(canvas, opacity);
        }

        // 2) 四重银白顶弧折光线 + 内弯翡翠青细线 + 外银青弧缘 + 悬空珊瑚红回声线
        DrawContourAccents(canvas, opacity);

        // 3) 左下实心宽体超斜 "SPEED" 柔冰蓝徽标（零深色描边，从右到左平滑渐隐）
        DrawSpeedWatermark(canvas);

        // 4) 主数字下方电光蓝激光细线
        DrawCenterLaserBeam(canvas);

        // 5) 静态左端锚定条与 #1..#31 利落半透下延投影（直轨清冷青灰、弯肘通透薄荷海青，#32..#38 严格零影）
        DrawStaticBarShadows(canvas, opacity);

        // 6) 1 格静态锚定条 + 38 格未点亮幽灵底槽
        DrawUnlitGhostTrack(canvas, opacity);
    }

    private void DrawSmokedCanopyGlass(SKCanvas canvas, float opacity)
    {
        using var canopyPath = BuildCanopyPath();

        using var layerPaint = new SKPaint { IsAntialias = true };
        var saved = canvas.SaveLayer(new SKRect(0, 0, DesignWidth, DesignHeight), layerPaint);
        try
        {
            // 真·超清透实机挡风玻璃：下部近蓝激光线处完全通透（0%–4%），仅顶弧与左穹肩轻盈聚起 ~16%–24% 柔烟熏玻璃感
            byte aTop = ScaleAlpha(74, opacity);       // ~23% @ 0.78
            byte aUpperMid = ScaleAlpha(34, opacity);  // ~10% @ 0.78
            byte aLowerMid = ScaleAlpha(12, opacity);  // ~3.7% @ 0.78
            using (var vShader = SKShader.CreateLinearGradient(
                       new SKPoint(0, 15.0f), new SKPoint(0, 78.0f),
                       [
                           new SKColor(18, 22, 34, aTop),
                           new SKColor(24, 30, 44, aUpperMid),
                           new SKColor(28, 36, 52, aLowerMid),
                           new SKColor(32, 40, 56, 0),
                       ],
                       [0f, 0.34f, 0.62f, 1f], SKShaderTileMode.Clamp))
            {
                _fillPaint.Color = SKColors.White;
                _fillPaint.Shader = vShader;
                canvas.DrawPath(canopyPath, _fillPaint);
                _fillPaint.Shader = null;
            }

            // 舱罩内部细节（裁剪在主舱罩内）
            canvas.Save();
            canvas.ClipPath(canopyPath, antialias: true);

            // (a) 左顶弧极柔和轻烟熏收边（白斑马线上不显暗灰框）
            using (var rimShadowShader = SKShader.CreateLinearGradient(
                       new SKPoint(30, 68), new SKPoint(215, 15),
                       [
                           new SKColor(16, 20, 32, ScaleAlpha(30, opacity)),
                           new SKColor(18, 22, 36, ScaleAlpha(20, opacity)),
                           new SKColor(18, 22, 36, 0),
                       ],
                       [0f, 0.54f, 1f], SKShaderTileMode.Clamp))
            using (var rimShadowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f))
            using (var rimShadowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 6.5f,
                Shader = rimShadowShader,
                MaskFilter = rimShadowBlur,
            })
            using (var archPath = BuildTopArchPath(0f))
            {
                canvas.DrawPath(archPath, rimShadowPaint);
            }

            // (b) 左侧驾驶舱 2x2 清晰明亮曲面磨砂反光窗格（纯靠四块明亮磨砂窗格间清澈负空间构筑中柱与横肋，白底绝无暗十字！）
            DrawCanopyWindshieldRibs(canvas, opacity);

            canvas.Restore();

            // 水平渐隐蒙版：左下柔隐起势 + 右侧在 km/h 处（x=325→448）顺滑淡出至完全透明，白色路面标线清澈穿透
            using var fadeMaskShader = SKShader.CreateLinearGradient(
                new SKPoint(22, 0), new SKPoint(452, 0),
                [
                    new SKColor(255, 255, 255, 0),
                    new SKColor(255, 255, 255, 195),
                    new SKColor(255, 255, 255, 255),
                    new SKColor(255, 255, 255, 218),
                    new SKColor(255, 255, 255, 92),
                    new SKColor(255, 255, 255, 18),
                    new SKColor(255, 255, 255, 0),
                ],
                [0f, 0.11f, 0.25f, 0.58f, 0.75f, 0.89f, 1f],
                SKShaderTileMode.Clamp);
            using var maskPaint = new SKPaint
            {
                BlendMode = SKBlendMode.DstIn,
                Shader = fadeMaskShader,
            };
            canvas.DrawRect(new SKRect(0, 0, DesignWidth, DesignHeight), maskPaint);
        }
        finally
        {
            canvas.RestoreToCount(saved);
        }
    }

    private void DrawCanopyWindshieldRibs(SKCanvas canvas, float opacity)
    {
        // 通透丝滑的 2x2 汽车座舱曲面玻璃反光窗格：柔和羽化（sigma=1.45）+ 外缘椭圆柔隐蒙版，
        // 依靠四块高光窗格之间干净的负空间缝隙形成斜中柱与曲面横肋——在深色柏油/金属灰上轻盈飘逸、四边自然融隐，在纯白斑马线上绝不出现人工暗十字！
        var paneBoost = Math.Clamp(0.68f + 0.32f * opacity, 0.68f, 1f);
        using var paneBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.45f);

        using (var layerPaint = new SKPaint { IsAntialias = true })
        {
            var saved = canvas.SaveLayer(new SKRect(56f, 20f, 200f, 88f), layerPaint);
            try
            {
                // 左上窗格
                using (var upperLeft = new SKPath())
                {
                    upperLeft.MoveTo(68f, 68.5f);
                    upperLeft.CubicTo(82f, 51.0f, 100f, 39.8f, 123.6f, 33.8f);
                    upperLeft.LineTo(125.2f, 50.6f);
                    upperLeft.CubicTo(105f, 56.2f, 91f, 65.0f, 77f, 75.5f);
                    upperLeft.Close();

                    using var s = SKShader.CreateLinearGradient(
                        new SKPoint(68f, 72f), new SKPoint(125f, 37f),
                        [
                            new SKColor(244, 249, 255, 0),
                            new SKColor(248, 252, 255, ScaleAlpha(52, paneBoost)),
                            new SKColor(255, 255, 255, ScaleAlpha(96, paneBoost)),
                        ],
                        [0f, 0.46f, 1f], SKShaderTileMode.Clamp);
                    using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Shader = s, MaskFilter = paneBlur };
                    canvas.DrawPath(upperLeft, p);
                }

                // 右上窗格（隔开 ~4.6px 柔和斜中柱负空间）
                using (var upperRight = new SKPath())
                {
                    upperRight.MoveTo(128.6f, 32.6f);
                    upperRight.CubicTo(148f, 28.2f, 168f, 27.0f, 188f, 27.8f);
                    upperRight.LineTo(183f, 41.6f);
                    upperRight.CubicTo(164f, 41.8f, 146f, 44.6f, 130.0f, 49.4f);
                    upperRight.Close();

                    using var s = SKShader.CreateLinearGradient(
                        new SKPoint(129f, 40f), new SKPoint(188f, 32f),
                        [
                            new SKColor(255, 255, 255, ScaleAlpha(90, paneBoost)),
                            new SKColor(248, 252, 255, ScaleAlpha(50, paneBoost)),
                            new SKColor(244, 248, 255, 0),
                        ],
                        [0f, 0.50f, 1f], SKShaderTileMode.Clamp);
                    using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Shader = s, MaskFilter = paneBlur };
                    canvas.DrawPath(upperRight, p);
                }

                // 左下窗格（隔开 ~3.2px 曲面横肋负空间）
                using (var lowerLeft = new SKPath())
                {
                    lowerLeft.MoveTo(82f, 76.5f);
                    lowerLeft.CubicTo(94f, 65.8f, 108f, 58.6f, 125.6f, 54.0f);
                    lowerLeft.LineTo(126.8f, 65.8f);
                    lowerLeft.CubicTo(112f, 69.6f, 100f, 74.2f, 89f, 80.0f);
                    lowerLeft.Close();

                    using var s = SKShader.CreateLinearGradient(
                        new SKPoint(92f, 77f), new SKPoint(126f, 54f),
                        [
                            new SKColor(242, 248, 255, 0),
                            new SKColor(246, 251, 255, ScaleAlpha(28, paneBoost)),
                            new SKColor(252, 254, 255, ScaleAlpha(58, paneBoost)),
                        ],
                        [0f, 0.45f, 1f], SKShaderTileMode.Clamp);
                    using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Shader = s, MaskFilter = paneBlur };
                    canvas.DrawPath(lowerLeft, p);
                }

                // 右下窗格
                using (var lowerRight = new SKPath())
                {
                    lowerRight.MoveTo(130.6f, 52.8f);
                    lowerRight.CubicTo(145f, 48.4f, 160f, 46.2f, 178f, 45.6f);
                    lowerRight.LineTo(172f, 56.8f);
                    lowerRight.CubicTo(157f, 57.6f, 144f, 60.4f, 131.6f, 64.6f);
                    lowerRight.Close();

                    using var s = SKShader.CreateLinearGradient(
                        new SKPoint(131f, 54f), new SKPoint(175f, 55f),
                        [
                            new SKColor(252, 254, 255, ScaleAlpha(54, paneBoost)),
                            new SKColor(246, 250, 255, ScaleAlpha(26, paneBoost)),
                            new SKColor(240, 248, 255, 0),
                        ],
                        [0f, 0.52f, 1f], SKShaderTileMode.Clamp);
                    using var p = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Shader = s, MaskFilter = paneBlur };
                    canvas.DrawPath(lowerRight, p);
                }

                // 二维椭圆外缘丝滑淡出蒙版：保留核心 2x2 十字窗格结构，四向外沿（左/下/右/上外沿）平滑归零融于路面
                var ellipseMatrix = SKMatrix.CreateTranslation(128f, 49f)
                    .PreConcat(SKMatrix.CreateScale(1.0f, 0.48f))
                    .PreConcat(SKMatrix.CreateTranslation(-128f, -49f));
                using var outerFadeShader = SKShader.CreateRadialGradient(
                    new SKPoint(128f, 49f), 62f,
                    [
                        new SKColor(255, 255, 255, 255),
                        new SKColor(255, 255, 255, 210),
                        new SKColor(255, 255, 255, 104),
                        new SKColor(255, 255, 255, 0),
                    ],
                    [0f, 0.48f, 0.78f, 1f],
                    SKShaderTileMode.Clamp,
                    ellipseMatrix);
                using var outerFadePaint = new SKPaint { BlendMode = SKBlendMode.DstIn, Shader = outerFadeShader };
                canvas.DrawRect(new SKRect(56f, 20f, 200f, 88f), outerFadePaint);
            }
            finally
            {
                canvas.RestoreToCount(saved);
            }
        }

        // 顶部内沿细腻银白流光
        using (var topSheen = new SKPath())
        {
            topSheen.MoveTo(44f, 62f);
            topSheen.CubicTo(76f, 32f, 130f, 19.6f, 206f, 18.8f);
            topSheen.LineTo(355f, 18.8f);
            using var sheenShader = SKShader.CreateLinearGradient(
                new SKPoint(44f, 62f), new SKPoint(355f, 18.8f),
                [
                    new SKColor(255, 255, 255, 0),
                    new SKColor(255, 255, 255, ScaleAlpha(26, paneBoost)),
                    new SKColor(255, 255, 255, ScaleAlpha(14, paneBoost)),
                    new SKColor(255, 255, 255, 0),
                ],
                [0f, 0.28f, 0.65f, 1f], SKShaderTileMode.Clamp);
            using var sheenBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.2f);
            using var sheenPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.2f,
                Shader = sheenShader,
                MaskFilter = sheenBlur,
            };
            canvas.DrawPath(topSheen, sheenPaint);
        }
    }

    private void DrawWingGlassVeil(SKCanvas canvas, float opacity)
    {
        // 严格限定在 #26..#38 转速条轨道边界内部（BuildWingTrackInteriorPath）的极轻色阶呼应薄纱：
        // #26..#33 极轻冷海青（alpha ~16-20）→ #34..#38 极轻暗绯红（alpha ~16-20），严禁溢出至条外玻璃边距或超过 #38 顶部切线！
        using var trackInteriorPath = BuildWingTrackInteriorPath();
        using var trackTintShader = SKShader.CreateLinearGradient(
            new SKPoint(425f, 94f), new SKPoint(568f, 35f),
            [
                new SKColor(44, 138, 134, 0),
                new SKColor(44, 138, 134, ScaleAlpha(18, opacity)),
                new SKColor(48, 132, 132, ScaleAlpha(20, opacity)),
                new SKColor(96, 84, 88, ScaleAlpha(14, opacity)),
                new SKColor(144, 46, 52, ScaleAlpha(18, opacity)),
                new SKColor(152, 42, 48, ScaleAlpha(20, opacity)),
                new SKColor(152, 42, 48, ScaleAlpha(16, opacity)),
            ],
            [0f, 0.26f, 0.56f, 0.72f, 0.82f, 0.94f, 1f], SKShaderTileMode.Clamp);
        _fillPaint.Color = SKColors.White;
        _fillPaint.Shader = trackTintShader;
        canvas.DrawPath(trackInteriorPath, _fillPaint);
        _fillPaint.Shader = null;
    }

    private void DrawContourAccents(SKCanvas canvas, float opacity)
    {
        var edgeBoost = Math.Clamp(0.60f + 0.40f * opacity, 0.60f, 1f);

        // 轮廓 1A–1D：左上四重清透冷银白曲面高光折线（绝无深灰铅笔线！在白底优雅淡融，在灰/柏油底清脆亮泽）
        // Line 1 (外主银白高光沿, inset=0.0)
        using (var arch0 = BuildTopArchPath(0f))
        using (var arch0Shader = SKShader.CreateLinearGradient(
                   new SKPoint(22f, 88f), new SKPoint(474f, 15f),
                   [
                       new SKColor(238, 246, 255, 0),
                       new SKColor(250, 253, 255, ScaleAlpha(216, edgeBoost)),
                       new SKColor(246, 250, 255, ScaleAlpha(164, edgeBoost)),
                       new SKColor(238, 245, 255, ScaleAlpha(52, edgeBoost)),
                       new SKColor(236, 244, 255, 0),
                   ],
                   [0f, 0.16f, 0.42f, 0.78f, 1f], SKShaderTileMode.Clamp))
        using (var arch0Paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.25f,
            StrokeCap = SKStrokeCap.Round,
            Shader = arch0Shader,
        })
        {
            canvas.DrawPath(arch0, arch0Paint);
        }

        // Line 2 (极细轻盈银白内折射游丝, inset=2.2)
        using (var arch1 = BuildTopArchPath(2.2f))
        using (var arch1Shader = SKShader.CreateLinearGradient(
                   new SKPoint(24f, 88.5f), new SKPoint(466f, 17f),
                   [
                       new SKColor(232, 242, 255, 0),
                       new SKColor(242, 248, 255, ScaleAlpha(72, edgeBoost)),
                       new SKColor(238, 246, 255, ScaleAlpha(52, edgeBoost)),
                       new SKColor(232, 242, 255, ScaleAlpha(16, edgeBoost)),
                       new SKColor(232, 242, 255, 0),
                   ],
                   [0f, 0.17f, 0.43f, 0.78f, 1f], SKShaderTileMode.Clamp))
        using (var arch1Paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.65f,
            StrokeCap = SKStrokeCap.Round,
            Shader = arch1Shader,
        })
        {
            canvas.DrawPath(arch1, arch1Paint);
        }

        // Line 3 (平行柔和内银白沿, inset=4.5)
        using (var arch2 = BuildTopArchPath(4.5f))
        using (var arch2Shader = SKShader.CreateLinearGradient(
                   new SKPoint(26f, 89f), new SKPoint(456f, 19f),
                   [
                       new SKColor(234, 244, 255, 0),
                       new SKColor(244, 250, 255, ScaleAlpha(142, edgeBoost)),
                       new SKColor(240, 248, 255, ScaleAlpha(104, edgeBoost)),
                       new SKColor(234, 244, 255, ScaleAlpha(30, edgeBoost)),
                       new SKColor(234, 244, 255, 0),
                   ],
                   [0f, 0.17f, 0.43f, 0.78f, 1f], SKShaderTileMode.Clamp))
        using (var arch2Paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.92f,
            StrokeCap = SKStrokeCap.Round,
            Shader = arch2Shader,
        })
        {
            canvas.DrawPath(arch2, arch2Paint);
        }

        // Line 4 (最内微光银白游丝, inset=6.8)
        using (var arch3 = BuildTopArchPath(6.8f))
        using (var arch3Shader = SKShader.CreateLinearGradient(
                   new SKPoint(28f, 89.5f), new SKPoint(444f, 21f),
                   [
                       new SKColor(228, 240, 255, 0),
                       new SKColor(238, 246, 255, ScaleAlpha(60, edgeBoost)),
                       new SKColor(234, 244, 255, ScaleAlpha(42, edgeBoost)),
                       new SKColor(228, 240, 255, ScaleAlpha(12, edgeBoost)),
                       new SKColor(228, 240, 255, 0),
                   ],
                   [0f, 0.18f, 0.44f, 0.76f, 1f], SKShaderTileMode.Clamp))
        using (var arch3Paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.60f,
            StrokeCap = SKStrokeCap.Round,
            Shader = arch3Shader,
        })
        {
            canvas.DrawPath(arch3, arch3Paint);
        }

        // 轮廓 1C：左侧内部幽微 S 形银白折光线（自 SPEED 右上方轻掠汇入激光基准线）
        using (var sCurve = BuildLeftInnerSCurvePath())
        using (var sShader = SKShader.CreateLinearGradient(
                   new SKPoint(118f, 80f), new SKPoint(218f, 65.2f),
                   [
                       new SKColor(220, 234, 246, 0),
                       new SKColor(226, 238, 250, ScaleAlpha(44, edgeBoost)),
                       new SKColor(234, 244, 254, ScaleAlpha(58, edgeBoost)),
                       new SKColor(222, 236, 248, ScaleAlpha(30, edgeBoost)),
                       new SKColor(218, 232, 246, 0),
                   ],
                   [0f, 0.24f, 0.58f, 0.84f, 1f], SKShaderTileMode.Clamp))
        using (var sPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.75f,
            StrokeCap = SKStrokeCap.Round,
            Shader = sShader,
        })
        {
            canvas.DrawPath(sCurve, sPaint);
        }

        // 轮廓 2A & 2B：内凹双轨分隔弧（上细银白柔线 + 下极细 1.0px 宝石翡翠青弯肘高光线）
        using (var sepUpper = BuildInnerSeparatorPath(0f))
        using (var sepUpperShader = SKShader.CreateLinearGradient(
                   new SKPoint(148f, 74f), new SKPoint(520f, 28f),
                   [
                       new SKColor(222, 238, 248, 0),
                       new SKColor(232, 244, 252, ScaleAlpha(138, edgeBoost)),
                       new SKColor(230, 244, 252, ScaleAlpha(148, edgeBoost)),
                       new SKColor(222, 240, 250, ScaleAlpha(104, edgeBoost)),
                       new SKColor(222, 240, 250, 0),
                   ],
                   [0f, 0.16f, 0.64f, 0.89f, 1f], SKShaderTileMode.Clamp))
        using (var sepUpperPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.88f,
            StrokeCap = SKStrokeCap.Round,
            Shader = sepUpperShader,
        })
        {
            canvas.DrawPath(sepUpper, sepUpperPaint);
        }

        using (var sepLower = BuildInnerSeparatorPath(2.6f))
        {
            // 直轨段极微淡青丝，弯肘 #24..#31 处亮澈如宝石翡翠绿松石细丝，向上内翼顺滑渐隐
            using var sepEmeraldShader = SKShader.CreateLinearGradient(
                new SKPoint(175f, 77f), new SKPoint(518f, 34f),
                [
                    new SKColor(54, 218, 198, 0),
                    new SKColor(58, 224, 204, ScaleAlpha(54, edgeBoost)),
                    new SKColor(46, 238, 212, ScaleAlpha(142, edgeBoost)),
                    new SKColor(68, 248, 224, ScaleAlpha(216, edgeBoost)),
                    new SKColor(62, 232, 214, ScaleAlpha(118, edgeBoost)),
                    new SKColor(54, 218, 198, 0),
                ],
                [0f, 0.24f, 0.56f, 0.72f, 0.88f, 1f], SKShaderTileMode.Clamp);
            using var sepEmeraldPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 0.98f,
                StrokeCap = SKStrokeCap.Round,
                Shader = sepEmeraldShader,
            };
            canvas.DrawPath(sepLower, sepEmeraldPaint);

            // 弯肘局部极精细翡翠高光芯（纤利克制 ~1.05px + 微弱 1.9px 柔晕）
            using var elbowGlowShader = SKShader.CreateLinearGradient(
                new SKPoint(366f, 77f), new SKPoint(504f, 45f),
                [
                    new SKColor(44, 240, 212, 0),
                    new SKColor(58, 248, 220, ScaleAlpha(76, edgeBoost)),
                    new SKColor(112, 255, 236, ScaleAlpha(92, edgeBoost)),
                    new SKColor(58, 244, 218, ScaleAlpha(44, edgeBoost)),
                    new SKColor(44, 240, 212, 0),
                ],
                [0f, 0.24f, 0.56f, 0.82f, 1f], SKShaderTileMode.Clamp);
            using var elbowGlowBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.85f);
            using var elbowGlowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.95f,
                StrokeCap = SKStrokeCap.Round,
                Shader = elbowGlowShader,
                MaskFilter = elbowGlowBlur,
            };
            canvas.DrawPath(sepLower, elbowGlowPaint);

            using var elbowCoreShader = SKShader.CreateLinearGradient(
                new SKPoint(378f, 77f), new SKPoint(500f, 47f),
                [
                    new SKColor(102, 255, 234, 0),
                    new SKColor(92, 255, 232, ScaleAlpha(192, edgeBoost)),
                    new SKColor(168, 255, 244, ScaleAlpha(232, edgeBoost)),
                    new SKColor(88, 246, 226, ScaleAlpha(118, edgeBoost)),
                    new SKColor(102, 255, 234, 0),
                ],
                [0f, 0.24f, 0.56f, 0.82f, 1f], SKShaderTileMode.Clamp);
            using var elbowCorePaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.02f,
                StrokeCap = SKStrokeCap.Round,
                Shader = elbowCoreShader,
            };
            canvas.DrawPath(sepLower, elbowCorePaint);
        }

        // 轮廓 3：右下外侧冷银青磨砂弧缘
        using (var bevelPath = BuildOuterBevelPath())
        {
            using var bevelSheenShader = SKShader.CreateLinearGradient(
                new SKPoint(316f, 105f), new SKPoint(604f, 27f),
                [
                    new SKColor(172, 224, 240, 0),
                    new SKColor(188, 232, 246, ScaleAlpha(24, edgeBoost)),
                    new SKColor(212, 240, 250, ScaleAlpha(36, edgeBoost)),
                    new SKColor(212, 240, 250, 0),
                ],
                [0f, 0.28f, 0.66f, 1f], SKShaderTileMode.Clamp);
            using var bevelSheenBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.90f);
            using var bevelSheenPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.4f,
                StrokeCap = SKStrokeCap.Round,
                Shader = bevelSheenShader,
                MaskFilter = bevelSheenBlur,
            };
            canvas.DrawPath(bevelPath, bevelSheenPaint);

            using var bevelShader = SKShader.CreateLinearGradient(
                new SKPoint(294f, 105f), new SKPoint(604f, 26f),
                [
                    new SKColor(165, 214, 232, 0),
                    new SKColor(176, 226, 242, ScaleAlpha(128, edgeBoost)),
                    new SKColor(208, 242, 252, ScaleAlpha(194, edgeBoost)),
                    new SKColor(220, 240, 248, ScaleAlpha(134, edgeBoost)),
                    new SKColor(220, 240, 248, 0),
                ],
                [0f, 0.22f, 0.56f, 0.89f, 1f], SKShaderTileMode.Clamp);
            using var bevelPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.15f,
                StrokeCap = SKStrokeCap.Round,
                Shader = bevelShader,
            };
            canvas.DrawPath(bevelPath, bevelPaint);
        }

        // 外侧悬空极细珊瑚红回声弧线（距外弧缘 ~4.8px，克制细腻零厚重红晕）
        using (var echoPath = BuildOuterRedEchoPath())
        using (var echoShader = SKShader.CreateLinearGradient(
                   new SKPoint(360f, 110f), new SKPoint(608f, 38f),
                   [
                       new SKColor(240, 104, 114, 0),
                       new SKColor(238, 96, 106, ScaleAlpha(56, edgeBoost)),
                       new SKColor(242, 104, 112, ScaleAlpha(74, edgeBoost)),
                       new SKColor(242, 104, 112, ScaleAlpha(34, edgeBoost)),
                       new SKColor(242, 104, 112, 0),
                   ],
                   [0f, 0.26f, 0.58f, 0.84f, 1f], SKShaderTileMode.Clamp))
        using (var echoPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.80f,
            StrokeCap = SKStrokeCap.Round,
            Shader = echoShader,
        })
        {
            canvas.DrawPath(echoPath, echoPaint);
        }
    }

    private void DrawSpeedWatermark(SKCanvas canvas)
    {
        // 实心粗体宽幅超斜 "SPEED"（零深色描边！）：
        // 1) 斜角严格匹配直轨转速条坡度 -(StraightTopShift / StraightHeight) = -0.668269（精确 33.75°），与左锚定条及 #1..#24 完全平行；
        // 2) 字高拉高使其顶部明显高出 StraightTopY (84.8)，且实测字形墨迹底沿精准齐平直轨投影底沿 (StraightBottomY + StraightShadowDy = 99.6)；
        // 3) 保持 v7.3 柔雾冰蓝 #5C94C0→#4A80AE 与自右 D 向左 S 丝滑渐隐。
        const string text = "SPEED";
        const float straightHeight = StraightBottomY - StraightTopY;          // 10.4f
        const float speedSlope = StraightTopShift / straightHeight;           // 6.95 / 10.4 = 0.66826923f (33.75°)
        const float speedSkewX = -speedSlope;
        const float targetBottomY = StraightBottomY + StraightShadowDy;       // 95.2 + 4.4 = 99.6f
        const float anchorGapX = 3.4f;                                        // D 最右斜沿距左锚定条左沿保持 3.4u 平行间隙

        _speedFont.MeasureText(text, out var bounds);
        var baselineY = targetBottomY - bounds.Bottom;
        var inkTopY = baselineY + bounds.Top;

        // 将左锚定条左沿按同斜率 33.75° 延伸至 targetBottomY，保证 D 最右斜边在全高度上与锚定条左沿严格保持 anchorGapX 水平间距
        var anchorLeftAtTargetBottom = AnchorX - StraightShadowDy * speedSlope;
        var rightInkAtBottomX = anchorLeftAtTargetBottom - anchorGapX;
        var originX = rightInkAtBottomX - bounds.Right;
        var leftInkX = originX + bounds.Left;

        // "SPEED" 上方极细渐隐冷蓝水平微线：严格窄于倾斜后 SPEED 顶沿宽度并居中（左右各内缩 15%），两端平滑淡出至 0，绝不探出 S 左侧或 D 右侧
        var topOffset = (targetBottomY - inkTopY) * speedSlope;
        var topLeftX = leftInkX + topOffset;
        var topRightX = rightInkAtBottomX + topOffset;
        var topWidth = topRightX - topLeftX;
        var inset = topWidth * 0.15f;
        var lineLeft = topLeftX + inset;
        var lineRight = topRightX - inset;
        var hairlineY = inkTopY - 2.4f;
        using (var lineShader = SKShader.CreateLinearGradient(
                   new SKPoint(lineLeft, hairlineY), new SKPoint(lineRight, hairlineY),
                   [
                       new SKColor(82, 146, 194, 0),
                       new SKColor(88, 152, 200, 44),
                       new SKColor(94, 158, 206, 60),
                       new SKColor(88, 152, 200, 44),
                       new SKColor(82, 146, 194, 0),
                   ],
                   [0f, 0.25f, 0.50f, 0.75f, 1f], SKShaderTileMode.Clamp))
        using (var linePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.78f,
            Shader = lineShader,
        })
        {
            canvas.DrawLine(lineLeft, hairlineY, lineRight, hairlineY, linePaint);
        }

        canvas.Save();
        canvas.Translate(0f, targetBottomY);
        canvas.Skew(speedSkewX, 0f);
        canvas.Translate(0f, -targetBottomY);

        using var horizFade = SKShader.CreateLinearGradient(
            new SKPoint(leftInkX, baselineY), new SKPoint(rightInkAtBottomX, baselineY),
            [
                new SKColor(255, 255, 255, 12),  // S 左缘 ~4.7%
                new SKColor(255, 255, 255, 32),  // P ~12.5%
                new SKColor(255, 255, 255, 62),  // E1 ~24%
                new SKColor(255, 255, 255, 86),  // E2 ~34%
                new SKColor(255, 255, 255, 102), // D 右缘 ~40%
            ],
            [0f, 0.26f, 0.54f, 0.80f, 1f], SKShaderTileMode.Clamp);
        using var vertColor = SKShader.CreateLinearGradient(
            new SKPoint(leftInkX, inkTopY), new SKPoint(leftInkX, targetBottomY),
            [
                new SKColor(92, 148, 192, 255),  // #5C94C0 上沿柔雾冰蓝
                new SKColor(82, 138, 184, 240),  // #528AB8 中段
                new SKColor(74, 128, 174, 212),  // #4A80AE 底沿微柔
            ],
            [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
        using var composedFill = SKShader.CreateCompose(vertColor, horizFade, SKBlendMode.Modulate);
        using var fillPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
            Shader = composedFill,
        };
        canvas.DrawText(text, originX, baselineY, _speedFont, fillPaint);

        canvas.Restore();
    }

    private static void DrawCenterLaserBeam(SKCanvas canvas)
    {
        const float y = 65.2f;
        const float x0 = 196f;
        const float x1 = 380f;

        // 外层电光蓝柔光晕
        using (var haloShader = SKShader.CreateLinearGradient(
                   new SKPoint(x0, y), new SKPoint(x1, y),
                   [
                       new SKColor(16, 124, 255, 0),
                       new SKColor(18, 134, 255, 84),
                       new SKColor(68, 198, 255, 138),
                       new SKColor(18, 134, 255, 84),
                       new SKColor(16, 124, 255, 0),
                   ],
                   [0f, 0.24f, 0.48f, 0.74f, 1f], SKShaderTileMode.Clamp))
        using (var haloBlur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.7f))
        using (var haloPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 5.2f,
            Shader = haloShader,
            MaskFilter = haloBlur,
        })
        {
            canvas.DrawLine(x0, y, x1, y, haloPaint);
        }

        // 中层饱和电光蓝光束
        using (var midShader = SKShader.CreateLinearGradient(
                   new SKPoint(x0, y), new SKPoint(x1, y),
                   [
                       new SKColor(18, 132, 255, 0),
                       new SKColor(22, 142, 255, 232),
                       new SKColor(136, 232, 255, 255),
                       new SKColor(22, 142, 255, 232),
                       new SKColor(18, 132, 255, 0),
                   ],
                   [0f, 0.24f, 0.48f, 0.74f, 1f], SKShaderTileMode.Clamp))
        using (var midPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.75f,
            Shader = midShader,
        })
        {
            canvas.DrawLine(x0, y, x1, y, midPaint);
        }

        // 核心极细青白高光芯
        using (var coreShader = SKShader.CreateLinearGradient(
                   new SKPoint(230f, y), new SKPoint(346f, y),
                   [
                       new SKColor(200, 246, 255, 0),
                       new SKColor(232, 252, 255, 238),
                       new SKColor(200, 246, 255, 0),
                   ],
                   [0f, 0.48f, 1f], SKShaderTileMode.Clamp))
        using (var corePaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 0.85f,
            Shader = coreShader,
        })
        {
            canvas.DrawLine(230f, y, 346f, y, corePaint);
        }
    }

    private void DrawStaticBarShadows(SKCanvas canvas, float opacity)
    {
        // 原味 2.5D 立体平移全息投影：零高斯模糊（MaskFilter = null）、纯平半透锐利边缘，直接绘制各格自身的平移副本！
        // 绘制于未点亮底槽之前，严格降低明度与不透明度使其作为柔和从属投影退居前景条之后，绝不在深色柏油上喧宾夺主；
        // #28..#29 原味留空、#30..#31 全长左下平移深海青投影、#32..#38 严格零影。
        var shadowBoost = Math.Clamp(0.78f + 0.22f * opacity, 0.78f, 1f);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Fill,
        };

        // (0) 静态左端锚定条：柔和从属冷钢蓝平透投影
        paint.Color = new SKColor(66, 92, 118, ScaleAlpha(36, shadowBoost));
        canvas.DrawPath(_anchorShadow, paint);

        // (1) 自适应条 #1..#31（其中 #28..#29 为 null 原味跳空，#32..#38 严格零影）
        for (var i = 0; i < ShadowCutoffCount; i++)
        {
            var shadowPath = _staticShadows[i];
            if (shadowPath is null) continue;

            byte r, g, b, alpha;
            if (i <= 9) // #1..#10 (i=0..9): 柔和冷钢蓝从属投影
            {
                r = 66;
                g = 92;
                b = 118;
                alpha = ScaleAlpha(36, shadowBoost);
            }
            else if (i <= 26) // #11..#27 (i=10..26): 沉静深海青从属投影（杜绝刺眼荧光亮青反超前景条）
            {
                var t = Math.Clamp((i - 9) / 7f, 0f, 1f);
                var bendBoost = Math.Clamp((i - 22) / 4f, 0f, 1f);
                r = (byte)MathF.Round(66 + (28 - 66) * t);   // 66 → 28
                g = (byte)MathF.Round(92 + (96 - 92) * t);   // 92 → 96
                b = (byte)MathF.Round(118 + (92 - 118) * t); // 118 → 92
                alpha = ScaleAlpha((byte)MathF.Round(36 + t * 3f + bendBoost * 5f), shadowBoost);
            }
            else // #30..#31 (i=29, 30): 宽阔弯肘全长左下平移沉静深海青从属投影
            {
                var k = i - 29; // 0 (#30) or 1 (#31)
                r = (byte)(24 - k * 2);
                g = (byte)(94 - k * 2);
                b = (byte)(88 - k * 2);
                alpha = ScaleAlpha((byte)(46 + k * 4), shadowBoost);
            }

            paint.Color = new SKColor(r, g, b, alpha);
            canvas.DrawPath(shadowPath, paint);
        }
    }

    private void DrawUnlitGhostTrack(SKCanvas canvas, float opacity)
    {
        var slotBoost = Math.Clamp(0.75f + 0.25f * opacity, 0.75f, 1f);

        // (0) 1 格静态左端未点亮装饰锚定条（清晰扎实的前景暗炭石板主体，永不点亮）
        _fillPaint.Shader = null;
        _fillPaint.Color = new SKColor(42, 50, 60, ScaleAlpha(138, slotBoost));
        canvas.DrawPath(_anchorSegment, _fillPaint);

        // (1) 38 格自适应未点亮底槽
        for (var i = 0; i < SegmentCount; i++)
        {
            if (i < StraightCount) // #1..#25: 清晰扎实的暗炭石板前景斜槽 (~52%–58% 不透明，深色柏油上稳居视觉主层)
            {
                var elbowBlend = Math.Clamp((i - 20) / 5f, 0f, 1f);
                var r = (byte)MathF.Round(42 - elbowBlend * 2f);
                var g = (byte)MathF.Round(50 + elbowBlend * 10f);
                var b = (byte)MathF.Round(60 + elbowBlend * 6f);
                var a = ScaleAlpha((byte)MathF.Round(138 + elbowBlend * 10f), slotBoost);
                _fillPaint.Shader = null;
                _fillPaint.Color = new SKColor(r, g, b, a);
                canvas.DrawPath(_segments[i], _fillPaint);
            }
            else if (i < ShadowCutoffCount) // #26..#31 (6 格弯肘): 扎实炭灰 → 沉静深海青石板前景弯条
            {
                var k = (i - StraightCount) / 5f; // 0..1
                var r = (byte)MathF.Round(40 + k * 4f);
                var g = (byte)MathF.Round(56 + k * 12f);
                var b = (byte)MathF.Round(64 + k * 8f);
                var a = ScaleAlpha((byte)MathF.Round(142 + k * 10f), slotBoost);
                _fillPaint.Shader = null;
                _fillPaint.Color = new SKColor(r, g, b, a);
                canvas.DrawPath(_segments[i], _fillPaint);
            }
            else if (i < 33) // #32..#33 (2 片宽阔扁平冷石板青中翼刃，零投影、间隙清澈)
            {
                var m = i - 31; // 0 or 1
                var r = (byte)(44 + m * 8);
                var g = (byte)(70 + m * 6);
                var b = (byte)(76 + m * 4);
                var a = ScaleAlpha((byte)(124 + m * 6), slotBoost);
                _fillPaint.Shader = null;
                _fillPaint.Color = new SKColor(r, g, b, a);
                canvas.DrawPath(_segments[i], _fillPaint);
            }
            else // #34..#38 (最后 5 片宽阔扁平自然半透暗绯红顶刃，零投影、柔和透现路面质感、顶沿水平齐切)
            {
                var t = (i - 33) / 4f; // 0..1 (#34..#38)
                var bounds = _segments[i].Bounds;
                var baseAlpha = ScaleAlpha((byte)MathF.Round(76 + t * 30f), slotBoost); // ~28% → ~39%
                var r = (byte)MathF.Round(112 + t * 44f);                               // 112 → 156
                var g = (byte)MathF.Round(52 - t * 12f);                                // 52 → 40
                var b = (byte)MathF.Round(56 - t * 12f);                                // 56 → 44

                using var bandShader = SKShader.CreateLinearGradient(
                    new SKPoint(bounds.Left, bounds.MidY), new SKPoint(bounds.Right, bounds.MidY),
                    [
                        new SKColor(r, g, b, (byte)(baseAlpha * 0.86f)),
                        new SKColor(r, g, b, baseAlpha),
                        new SKColor(r, g, b, (byte)(baseAlpha * 0.92f)),
                    ],
                    [0f, 0.55f, 1f], SKShaderTileMode.Clamp);
                _fillPaint.Color = SKColors.White;
                _fillPaint.Shader = bandShader;
                canvas.DrawPath(_segments[i], _fillPaint);
                _fillPaint.Shader = null;
            }
        }
    }

}
