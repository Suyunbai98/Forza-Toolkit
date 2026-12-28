using System.Globalization;
using SkiaSharp;

namespace FH6Manager.App.Hud.Rendering;

/// <summary>
/// 预设 04「流光弧影」v7 超透实机质感版：
/// 超清透实机挡风玻璃舱罩 + 左侧 2x2 清晰曲面窗格反光 + 实心宽体超斜 SPEED 徽标 +
/// 1 格静态左端未点亮锚定条 + 38 格自适应（25 直轨 + 13 扁平舒展尾翼）转速轨 +
/// 仅限锚定条与 #1..#31 的利落半透下延投影（#32..#38 严格零投影）+ 顶部/左侧内嵌深色倒角与克制 LED 微光。
/// 静态底板与满格发光层离屏烘焙，每帧仅做 DrawImage + 矢量点亮 + 文字，零实时模糊与零热路径堆分配。
/// </summary>
public sealed class AeroCurveRenderer : IHudRenderer
{
    public const float DesignWidth = 620f;
    public const float DesignHeight = 124f;

    private const int SegmentCount = 38;
    private const int StraightCount = 25;
    private const int WingCount = SegmentCount - StraightCount; // 13 (#26..#38)
    private const int RedlineStart = 30; // bars #31..#38 (0-based 30..37)
    private const int ShadowCutoffCount = 31; // 仅锚定条与 #1..#31 (0-based 0..30) 具静态下延投影，#32..#38 (i >= 31) 严格零影

    // 1 格静态左端未点亮装饰锚定条 + 25 格直轨前倾平行四边形（/，#1..#24 约 33.75° 激进气动斜角，#25 顺滑缓转 ~26.6° 衔接弯肘）
    private const float AnchorX = 109.45f;
    private const float StraightStep = 11.15f;
    private const float StraightStartX = AnchorX + StraightStep; // 120.60f (#1 起始位置)
    private const float StraightWidth = 6.25f;
    private const float StraightTopY = 84.8f;
    private const float StraightBottomY = 95.2f;
    private const float StraightTopShift = 6.95f;

    // 独立内/外三次贝塞尔样条（非同心外扩：#26 起弯，#27 渐转竖直，#32..#38 扁平舒展、顶部水平齐切于 y=34.5）
    private static readonly SKPoint InnerP0 = new(404.55f, 84.8f);
    private static readonly SKPoint InnerP1 = new(457.0f, 84.8f);
    private static readonly SKPoint InnerP2 = new(502.5f, 72.5f);
    private static readonly SKPoint InnerP3 = new(532.0f, 34.5f);

    private static readonly SKPoint OuterP0 = new(400.20f, 95.2f);
    private static readonly SKPoint OuterP1 = new(498.5f, 96.8f);
    private static readonly SKPoint OuterP2 = new(568.0f, 85.5f);
    private static readonly SKPoint OuterP3 = new(600.0f, 34.5f);

    // 38 格实机色阶：#1..#9 电光宝蓝 → #10..#11 天蓝过渡 → #12..#24 霓虹青薄荷 → #25..#27 鲜薄荷/鼠尾草绿 → #28..#30 橄榄灰/暖古铜/陶红 → #31..#38 珊瑚绯红/炽红
    private static readonly (int Index, SKColor Color)[] ColorStops =
    [
        (0,  SKColor.Parse("#006EFF")), // #1
        (8,  SKColor.Parse("#0892FF")), // #9
        (9,  SKColor.Parse("#24C2F8")), // #10
        (10, SKColor.Parse("#4CE2EE")), // #11
        (11, SKColor.Parse("#3CF0DF")), // #12
        (17, SKColor.Parse("#2CECD4")), // #18
        (23, SKColor.Parse("#20E8CA")), // #24
        (24, SKColor.Parse("#38D8B2")), // #25
        (25, SKColor.Parse("#64BD9E")), // #26
        (26, SKColor.Parse("#76B294")), // #27
        (27, SKColor.Parse("#929480")), // #28
        (28, SKColor.Parse("#B4846E")), // #29
        (29, SKColor.Parse("#C85846")), // #30
        (30, SKColor.Parse("#E63230")), // #31
        (32, SKColor.Parse("#FA2026")), // #33
        (37, SKColor.Parse("#FF1E26")), // #38
    ];

    private static readonly SKColor TextBright = SKColors.White;
    private static readonly SKColor TextDim = new(198, 203, 210, 222);
    private static readonly SKColor TextSub = new(168, 174, 182, 224);
    private static readonly SKColor TextShadow = new(8, 12, 22, 74);
    private static readonly SKColor TextHalo = new(10, 14, 24, 20);
    private static readonly SKColor TextSubShadow = new(8, 12, 22, 54);
    private static readonly SKColor TextSubHalo = new(10, 14, 24, 16);
    private static readonly SKColor RedlineGear = SKColor.Parse("#FF2A36");
    private static readonly SKColor RedlineBlinkBar = SKColor.Parse("#FF4850");

    private static readonly string[] Digits = ["0", "1", "2", "3", "4", "5", "6", "7", "8", "9"];
    private const float GlowPad = 14f;
    private const float GlowBakeScale = 3f;
    private static readonly SKSamplingOptions BilinearSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    // 读数排版锚点（紧凑居中：Gear | 158 km/h 5.0 kRPM）
    private const float GearRightX = 216.5f;
    private const float DividerX = 229.0f;
    private const float DigitsLeft = 241.0f;
    private const float MainBaseline = 60.2f;
    private const float UnitBaseline = 45.8f;
    private const float RpmBaseline = 59.4f;
    private const float SkewPivotY = 44.0f;
    private const float SkewX = -0.185f;

    private readonly SKPath _anchorSegment;
    private readonly SKPath _anchorShadow;
    private readonly SKPath[] _segments = new SKPath[SegmentCount];
    private readonly SKPath[] _segmentBevels = new SKPath[SegmentCount];
    private readonly SKPath[] _glowClips = new SKPath[SegmentCount + 1];
    private readonly SKColor[] _segmentColors = new SKColor[SegmentCount];
    private readonly SKShader?[] _segmentShaders = new SKShader?[SegmentCount];
    private readonly SKShader?[] _blinkRedShaders = new SKShader?[SegmentCount];
    private readonly SKPath?[] _staticShadows = new SKPath?[ShadowCutoffCount];

    private SKImage? _staticLayer;
    private SKImage? _litGlowLayer;
    private float _cachedBackdrop = -1f;
    private float _cachedScaleX = -1f;
    private float _cachedScaleY = -1f;
    private bool _disposed;

    private readonly SKPaint _fillPaint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _bevelStrokePaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 0.96f,
        StrokeJoin = SKStrokeJoin.Round,
        StrokeCap = SKStrokeCap.Round,
        Color = new SKColor(10, 14, 22, 232),
    };
    private readonly SKPaint _fineOutlinePaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 0.36f,
        StrokeJoin = SKStrokeJoin.Round,
        Color = new SKColor(10, 14, 22, 46),
    };
    private readonly SKPaint _textPaint = new() { IsAntialias = true, Color = TextBright };
    private readonly SKPaint _shadowPaint = new() { IsAntialias = true, Color = TextShadow };
    private readonly SKPaint _haloPaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 0.85f,
        StrokeJoin = SKStrokeJoin.Round,
        Color = TextHalo,
    };
    private readonly SKPaint _dividerPaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1.65f,
        StrokeCap = SKStrokeCap.Butt,
        Color = new SKColor(174, 182, 194, 182),
    };
    private readonly SKPaint _dividerShadowPaint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeWidth = 1.8f,
        StrokeCap = SKStrokeCap.Butt,
        Color = new SKColor(8, 12, 22, 48),
    };
    private readonly SKPaint _staleLayerPaint = new() { Color = new SKColor(255, 255, 255, 140) };

    private readonly SKFont _gearFont = new(HudFonts.BarlowExtraBold, 51f);
    private readonly SKFont _digitFont = new(HudFonts.BarlowExtraBold, 51f);
    private readonly SKFont _unitFont = new(HudFonts.BarlowBold, 14.5f);
    private readonly SKFont _rpmFont = new(HudFonts.BarlowBold, 14.5f);
    private readonly SKFont _speedFont = new(HudFonts.BarlowExtraBold, 26.2f) { ScaleX = 1.28f };
    private readonly float _digitSlotWidth;
    private readonly float[] _digitWidths = new float[10];
    private readonly float _unitX;

    private readonly string[] _krpmCache = new string[201];

    public AeroCurveRenderer()
    {
        var maxDigitW = 0f;
        for (var d = 0; d < 10; d++)
        {
            _digitWidths[d] = _digitFont.MeasureText(Digits[d]);
            if (_digitWidths[d] > maxDigitW) maxDigitW = _digitWidths[d];
        }

        _digitSlotWidth = MathF.Ceiling(maxDigitW) + 2.2f;
        _unitX = DigitsLeft + 3f * _digitSlotWidth + 6.0f;

        for (var i = 0; i < _krpmCache.Length; i++)
            _krpmCache[i] = string.Concat((i / 10f).ToString("0.0", CultureInfo.InvariantCulture), " kRPM");

        BuildAnchorSegment(out _anchorSegment, out _anchorShadow);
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

            // 100% 自适应归一化转速比例：由上游 HudTelemetryAdapter 按当前车辆动态 EngineMaxRpm 计算 RpmRatio，
            // 严禁硬编码每格 RPM 或固定红线上限（frame.Rpm 仅用于数值 kRPM 显示）。
            var ratio = frame.Stale || !float.IsFinite(frame.RpmRatio) ? 0f : Math.Clamp(frame.RpmRatio, 0f, 1f);
            var active = Math.Clamp((int)MathF.Round(ratio * SegmentCount), 0, SegmentCount);

            // 1) 按活跃格数裁剪预烘焙克制 LED 微光层（仅 #1..#27 具微光，#28..#38 严格零光晕以保全 #30..#31 锐利薄荷青立体投影与 #32..#38 零影）
            var glowCount = Math.Min(active, 27);
            if (glowCount > 0 && _litGlowLayer is not null)
            {
                canvas.Save();
                canvas.ClipPath(_glowClips[glowCount], antialias: true);
                canvas.DrawImage(_litGlowLayer, new SKRect(0, 0, DesignWidth, DesignHeight), BilinearSampling);
                canvas.Restore();
            }

            // 2) 点亮格：顶部微光泽渐变填充 + 顶部/左侧内嵌深色倒角 + 极细柔和轮廓
            var blinkRed = !frame.Stale && frame.Redline && frame.Blink;
            for (var i = 0; i < active; i++)
            {
                var shader = blinkRed && i >= RedlineStart ? _blinkRedShaders[i] : _segmentShaders[i];
                if (shader is not null)
                {
                    _fillPaint.Color = SKColors.White;
                    _fillPaint.Shader = shader;
                }
                else
                {
                    _fillPaint.Shader = null;
                    _fillPaint.Color = blinkRed && i >= RedlineStart ? RedlineBlinkBar : _segmentColors[i];
                }

                canvas.DrawPath(_segments[i], _fillPaint);
                canvas.DrawPath(_segments[i], _fineOutlinePaint);
                canvas.DrawPath(_segmentBevels[i], _bevelStrokePaint);
            }

            _fillPaint.Shader = null;

            // 3) 斜体主读数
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
        var speed = stale || !float.IsFinite(frame.SpeedKmh)
            ? 0
            : Math.Clamp((int)MathF.Round(frame.SpeedKmh), 0, 999);
        var gear = stale ? "-" : (string.IsNullOrEmpty(frame.Gear) ? "N" : frame.Gear);
        var gearColor = frame.Redline && frame.Blink && !stale ? RedlineGear : TextBright;

        canvas.Save();
        canvas.Translate(0, SkewPivotY);
        canvas.Skew(SkewX, 0);
        canvas.Translate(0, -SkewPivotY);

        // 挡位（右对齐于分隔线左侧固定锚点）
        var gearW = _gearFont.MeasureText(gear);
        DrawTextShadowed(canvas, gear, GearRightX - gearW, MainBaseline, _gearFont, gearColor, TextShadow, TextHalo, 0.90f);

        // 细斜竖分隔线（自带柔和微投影以确保白斑马线背景同样清晰）
        canvas.DrawLine(DividerX + 0.7f, 31.2f, DividerX + 0.7f, 57.7f, _dividerShadowPaint);
        canvas.DrawLine(DividerX, 30.5f, DividerX, 57.0f, _dividerPaint);

        // 3 位固定等宽车速槽位：speed == 0 全暗 000；1..99 前导零暗显；100..999 全亮（>999 钳位于 999）
        var d0 = speed / 100;
        var d1 = (speed / 10) % 10;
        var d2 = speed % 10;

        var dim0 = stale || speed < 100;
        var dim1 = stale || speed < 10;
        var dim2 = stale || speed == 0;

        DrawDigitInSlot(canvas, d0, 0, dim0 ? TextDim : TextBright);
        DrawDigitInSlot(canvas, d1, 1, dim1 ? TextDim : TextBright);
        DrawDigitInSlot(canvas, d2, 2, dim2 ? TextDim : TextBright);

        // 单位与 kRPM（紧贴 3 位数字右侧；frame.Rpm 仅用于数值显示，不影响自适应转速条格数）
        var unit = string.IsNullOrEmpty(frame.SpeedUnit) ? "km/h" : frame.SpeedUnit;
        DrawTextShadowed(canvas, unit, _unitX, UnitBaseline, _unitFont, TextSub, TextSubShadow, TextSubHalo, 0.65f);

        var tenths = stale ? 0 : Math.Max(0, (int)MathF.Round(frame.Rpm / 100f));
        var krpmText = tenths < _krpmCache.Length
            ? _krpmCache[tenths]
            : string.Concat((tenths / 10f).ToString("0.0", CultureInfo.InvariantCulture), " kRPM");
        DrawTextShadowed(canvas, krpmText, _unitX, RpmBaseline, _rpmFont, TextSub, TextSubShadow, TextSubHalo, 0.65f);

        canvas.Restore();
    }

    private void DrawDigitInSlot(SKCanvas canvas, int digit, int slotIndex, SKColor color)
    {
        var slotX = DigitsLeft + slotIndex * _digitSlotWidth;
        var offsetX = (_digitSlotWidth - _digitWidths[digit]) * 0.5f;
        DrawTextShadowed(canvas, Digits[digit], slotX + offsetX, MainBaseline, _digitFont, color, TextShadow, TextHalo, 0.90f);
    }

    private void DrawTextShadowed(
        SKCanvas canvas,
        string text,
        float x,
        float baseline,
        SKFont font,
        SKColor color,
        SKColor shadowColor,
        SKColor haloColor,
        float haloWidth)
    {
        // 轻柔右下投影 + 极微暗背衬：零实时模糊，在纯白斑马线上清透自然无生硬黑圈，在深色柏油上利落立体
        _shadowPaint.Color = shadowColor;
        canvas.DrawText(text, x + 0.78f, baseline + 1.15f, font, _shadowPaint);

        _haloPaint.Color = haloColor;
        _haloPaint.StrokeWidth = haloWidth;
        canvas.DrawText(text, x, baseline, font, _haloPaint);

        _textPaint.Color = color;
        canvas.DrawText(text, x, baseline, font, _textPaint);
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
            using (var rimShadowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 6.5f,
                Shader = rimShadowShader,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 2.5f),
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
            using var sheenPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.2f,
                Shader = sheenShader,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.2f),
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
            using var elbowGlowPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.95f,
                StrokeCap = SKStrokeCap.Round,
                Shader = elbowGlowShader,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.85f),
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
            using var bevelSheenPaint = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2.4f,
                StrokeCap = SKStrokeCap.Round,
                Shader = bevelSheenShader,
                MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 0.90f),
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
        using (var haloPaint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 5.2f,
            Shader = haloShader,
            MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 1.7f),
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

    private static byte ScaleAlpha(byte baseAlpha, float factor) =>
        (byte)Math.Clamp(MathF.Round(baseAlpha * factor), 0f, 255f);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _staticLayer?.Dispose();
        _staticLayer = null;
        _litGlowLayer?.Dispose();
        _litGlowLayer = null;

        _anchorSegment.Dispose();
        _anchorShadow.Dispose();
        foreach (var p in _segments) p?.Dispose();
        foreach (var p in _segmentBevels) p?.Dispose();
        foreach (var p in _glowClips) p?.Dispose();
        foreach (var s in _segmentShaders) s?.Dispose();
        foreach (var s in _blinkRedShaders) s?.Dispose();
        foreach (var s in _staticShadows) s?.Dispose();

        _fillPaint.Dispose();
        _bevelStrokePaint.Dispose();
        _fineOutlinePaint.Dispose();
        _textPaint.Dispose();
        _shadowPaint.Dispose();
        _haloPaint.Dispose();
        _dividerPaint.Dispose();
        _dividerShadowPaint.Dispose();
        _staleLayerPaint.Dispose();

        _gearFont.Dispose();
        _digitFont.Dispose();
        _unitFont.Dispose();
        _rpmFont.Dispose();
        _speedFont.Dispose();
    }
}
