using System.Diagnostics;
using FH6Manager.Core.Cars;
using FH6Manager.Core.Telemetry;

namespace FH6Manager.App.Hud;

/// <summary>把 UDP 遥测包转换为 HUD 内部帧模型（整形、平滑、DRS、G 值）。</summary>
public interface IHudTelemetryAdapter
{
    void SetCatalog(CarCatalog? catalog);
    void ResetGForcePeak();
    HudFrame BuildFrame(in TelemetryPacket packet, bool hasData, bool stale);
    GForceFrame BuildGForceFrame(in TelemetryPacket packet, bool hasData);
    TireFrame BuildTireFrame(in TelemetryPacket packet, bool hasData);
    SuspensionFrame BuildSuspensionFrame(in TelemetryPacket packet, bool hasData);
}

public sealed class HudTelemetryAdapter : IHudTelemetryAdapter
{
    private readonly Func<HudSettings> _settings;
    private readonly Func<long> _tickSource;
    private readonly DrsEvaluator _drs = new();

    private float _smoothedRpm;
    private float _smoothedThrottle;
    private float _smoothedBrake;
    private string _gear = "N";
    private bool _blink;
    private DateTime _lastBlinkAt;
    private CarCatalog? _catalog;
    private int _lastCarId;
    private DrsCarEntry? _drsCar;
    private string? _drsCatalogName;
    private long _lastTickTimestamp;
    private long _lastGForceTimestamp;
    private DrsState _drsState;

    private float _gLat;
    private float _gLon;
    private float _gPeak;

    public HudTelemetryAdapter(Func<HudSettings> settings, Func<long>? tickSource = null)
    {
        _settings = settings;
        _tickSource = tickSource ?? (() => Stopwatch.GetTimestamp());
    }

    public void SetCatalog(CarCatalog? catalog)
    {
        _catalog = catalog;
        _drs.Reset();
        _lastCarId = 0;
        _drsCar = null;
        _drsCatalogName = null;
    }

    public void ResetGForcePeak() => _gPeak = 0;

    public HudFrame BuildFrame(in TelemetryPacket packet, bool hasData, bool stale)
    {
        var settings = _settings();
        var maxRpm = hasData && packet.EngineMaxRpm > 1 ? packet.EngineMaxRpm : 10000f;
        var targetRpm = hasData ? Math.Clamp(packet.CurrentEngineRpm / maxRpm, 0f, 1f) : 0f;
        var targetThrottle = hasData ? packet.Throttle / 255f : 0f;
        var targetBrake = hasData ? packet.Brake / 255f : 0f;

        // 以帧间隔 dt 归一化 EMA（60Hz 基准），30/60/120fps 下手感一致；首帧按 1/60s。
        var nowTs = _tickSource();
        var delta = _lastTickTimestamp == 0
            ? TimeSpan.FromSeconds(1.0 / 60.0)
            : Stopwatch.GetElapsedTime(_lastTickTimestamp, nowTs);
        _lastTickTimestamp = nowTs;
        if (delta > TimeSpan.FromMilliseconds(250)) delta = TimeSpan.FromMilliseconds(250);
        if (delta < TimeSpan.Zero) delta = TimeSpan.Zero;
        var dt = delta.TotalSeconds;

        // 油门/刹车保留轻量平滑（视觉更稳），转速快速跟随
        _smoothedThrottle = Smooth(_smoothedThrottle, targetThrottle, settings.ClampedThrottleEma, dt);
        _smoothedBrake = Smooth(_smoothedBrake, targetBrake, settings.ClampedThrottleEma, dt);
        _smoothedRpm = Smooth(_smoothedRpm, targetRpm, settings.ClampedRpmEma, dt);

        if (!hasData || packet.IsRaceOn == 0)
        {
            // 非比赛或无数据：空挡
            _gear = "N";
        }
        else if (packet.Gear == 11)
        {
            // 换挡中：保持上一挡
        }
        else if (packet.Gear == 0)
        {
            // 比赛中 Gear == 0 是倒挡 R（Forza Data Out 协议）
            _gear = "R";
        }
        else
        {
            _gear = packet.Gear.ToString();
        }

        var racing = hasData && packet.IsRaceOn != 0;
        if (racing)
        {
            var carOrdinal = packet.CarOrdinal;
            if (carOrdinal != _lastCarId)
            {
                _lastCarId = carOrdinal;
                _drs.Reset();

                // 仅在切车时查一次 DRS 车辆表与车型表，逐帧复用缓存。
                _drsCar = DrsCars.All.FirstOrDefault(c => c.CarId == carOrdinal);
                _drsCatalogName = _catalog is not null && _catalog.TryGet(carOrdinal, out var info)
                    ? info.Name
                    : null;
            }

            _drsState = _drs.Update(_drsCar, _drsCatalogName, packet.Speed * 3.6f,
                packet.Brake / 255f, delta);
        }
        else
        {
            _drs.Reset();
            _drsState = default;
        }

        var mph = settings.Units.Equals("mph", StringComparison.OrdinalIgnoreCase);
        var speed = hasData && float.IsFinite(packet.Speed) ? packet.Speed * (mph ? 2.2369363f : 3.6f) : 0f;

        var rawPower = hasData && float.IsFinite(packet.Power) ? Math.Max(0f, packet.Power / 1000f) : 0f;
        var (rawPowerValue, powerUnit) = settings.PowerUnit.ToUpperInvariant() switch
        {
            "PS" => (rawPower * 1.35962f, "PS"),
            "HP" => (rawPower * 1.34102f, "HP"),
            _ => (rawPower, "kW"),
        };
        var powerValue = Quantize(rawPowerValue, 1f);

        var torque = Quantize(hasData && float.IsFinite(packet.Torque) ? Math.Max(0f, packet.Torque) : 0f, 1f);
        var boostBar = Quantize(hasData && float.IsFinite(packet.Boost) ? Math.Max(0f, packet.Boost * 0.0689476f) : 0f, 0.01f);
        var clutch = hasData ? packet.Clutch / 255f : 0f;
        var handbrake = hasData ? packet.Handbrake / 255f : 0f;
        var rpm = hasData && float.IsFinite(packet.CurrentEngineRpm) ? (int)MathF.Round(packet.CurrentEngineRpm) : 0;

        var redline = _smoothedRpm >= 0.95f;
        var now = DateTime.UtcNow;
        if (now - _lastBlinkAt > TimeSpan.FromMilliseconds(250))
        {
            _blink = !_blink;
            _lastBlinkAt = now;
        }

        // 帧值按显示精度量化，避免 EMA 收敛尾部的亚像素差异持续触发无意义重绘。
        var rpmRatio = Quantize(_smoothedRpm, 1f / 500f);
        var throttle = Quantize(_smoothedThrottle, 1f / 200f);
        var brake = Quantize(_smoothedBrake, 1f / 200f);

        return new HudFrame(
            float.IsFinite(speed) ? MathF.Round(speed) : 0f,
            rpm,
            rpmRatio,
            _gear,
            throttle,
            brake,
            Quantize(clutch, 1f / 200f),
            Quantize(handbrake, 1f / 200f),
            powerValue,
            powerUnit,
            torque,
            boostBar,
            racing,
            mph ? "MPH" : "KM/H",
            redline,
            hasData && packet.Gear == 11,
            stale,
            redline && _blink,
            _drsState.Supported,
            _drsState.Active);
    }

    public GForceFrame BuildGForceFrame(in TelemetryPacket packet, bool hasData)
    {
        var settings = _settings();
        var lateral = hasData ? packet.AccelerationX / 9.80665f : 0f;
        var longitudinal = hasData ? packet.AccelerationZ / 9.80665f : 0f;

        var nowTs = _tickSource();
        var gDelta = _lastGForceTimestamp == 0
            ? TimeSpan.FromSeconds(1.0 / 60.0)
            : Stopwatch.GetElapsedTime(_lastGForceTimestamp, nowTs);
        _lastGForceTimestamp = nowTs;
        if (gDelta > TimeSpan.FromMilliseconds(250)) gDelta = TimeSpan.FromMilliseconds(250);
        if (gDelta < TimeSpan.Zero) gDelta = TimeSpan.Zero;
        var gDt = gDelta.TotalSeconds;

        _gLat = Smooth(_gLat, lateral, settings.ClampedGForceEma, gDt);
        _gLon = Smooth(_gLon, longitudinal, settings.ClampedGForceEma, gDt);

        var currentG = MathF.Sqrt(_gLat * _gLat + _gLon * _gLon);
        var instantG = MathF.Sqrt(lateral * lateral + longitudinal * longitudinal);

        // 仅比赛中、有限、且低于合理物理阈值（碰撞/复位/切车尖峰）的瞬时 G 才计入 MAX。
        if (hasData && packet.IsRaceOn != 0 && float.IsFinite(instantG) && instantG < 15f)
            _gPeak = MathF.Max(_gPeak, instantG);

        // 与 UI 的两位小数显示严格对齐；_gPeak 内部保留精确值，仅输出量化。
        return new GForceFrame(
            Quantize(_gLat, 0.01f),
            Quantize(_gLon, 0.01f),
            Quantize(currentG, 0.01f),
            Quantize(_gPeak, 0.01f));
    }

    public TireFrame BuildTireFrame(in TelemetryPacket packet, bool hasData)
    {
        var settings = _settings();
        var useF = settings.Tire.Unit.Equals("F", StringComparison.OrdinalIgnoreCase);
        float Convert(float f) => useF ? f : (f - 32f) * 5f / 9f;
        float Temp(float f) => Quantize(hasData ? Convert(f) : 0f, 0.5f);
        float Slip(float f) => Quantize(hasData ? MathF.Abs(f) : 0f, 0.01f);

        return new TireFrame(
            Temp(packet.TireTempFrontLeft),
            Temp(packet.TireTempFrontRight),
            Temp(packet.TireTempRearLeft),
            Temp(packet.TireTempRearRight),
            Slip(packet.TireSlipRatioFrontLeft),
            Slip(packet.TireSlipRatioFrontRight),
            Slip(packet.TireSlipRatioRearLeft),
            Slip(packet.TireSlipRatioRearRight),
            useF ? "F" : "C");
    }

    public SuspensionFrame BuildSuspensionFrame(in TelemetryPacket packet, bool hasData) =>
        new(
            Quantize(hasData ? Math.Clamp(packet.SuspensionTravelFrontLeft, 0f, 1f) : 0f, 0.01f),
            Quantize(hasData ? Math.Clamp(packet.SuspensionTravelFrontRight, 0f, 1f) : 0f, 0.01f),
            Quantize(hasData ? Math.Clamp(packet.SuspensionTravelRearLeft, 0f, 1f) : 0f, 0.01f),
            Quantize(hasData ? Math.Clamp(packet.SuspensionTravelRearRight, 0f, 1f) : 0f, 0.01f));

    private static float Quantize(float value, float step) =>
        float.IsFinite(value) ? MathF.Round(value / step) * step : 0f;

    private static float Smooth(float current, float target, double alpha, double dtSeconds)
    {
        // NaN/Infinity 会通过 EMA 永久污染状态：目标非有限时忽略本次样本；
        // 当前状态非有限时复位为 0，保证后续样本能恢复正常。
        if (!float.IsFinite(target))
            return float.IsFinite(current) ? current : 0f;
        if (!float.IsFinite(current))
            current = 0f;

        if (alpha <= 0) return target;

        // 以 60Hz 为基准换算：30fps 两帧等效 60fps 一帧，120fps 半帧只走一半时间。
        var clamped = (float)Math.Clamp(alpha, 0.0, 1.0);
        var effective = 1f - MathF.Pow(1f - clamped, (float)(dtSeconds * 60.0));
        return current + (target - current) * effective;
    }
}
