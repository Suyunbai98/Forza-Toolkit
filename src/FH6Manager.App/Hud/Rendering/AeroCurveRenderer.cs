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
public sealed partial class AeroCurveRenderer : IHudRenderer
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
