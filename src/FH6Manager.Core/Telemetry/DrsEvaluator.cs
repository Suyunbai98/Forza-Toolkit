using FH6Manager.Core.Cars;

namespace FH6Manager.Core.Telemetry;

public readonly record struct DrsState(bool Supported, bool Active);

/// <summary>
/// 规则推断 DRS：支持车辆 + 速度阈值 + 刹车为 0 + 油门 &gt;75% 持续 0.8s；
/// 刹车 &gt;25% 持续 0.5s 后锁灭，松开刹车复位。
/// </summary>
public sealed class DrsEvaluator
{
    private static readonly TimeSpan ThrottleDelay = TimeSpan.FromSeconds(0.8);
    private static readonly TimeSpan BrakeOffDelay = TimeSpan.FromSeconds(0.5);

    private TimeSpan _throttleAbove;
    private TimeSpan _brakeAbove;
    private bool _brakeLatch;
    private bool _active;

    public DrsState Update(DrsCarEntry? car, string? catalogName, float speedKmh,
        float brake, float throttle, TimeSpan delta)
    {
        var supported = car is not null &&
                        !string.IsNullOrWhiteSpace(catalogName) &&
                        DrsCars.NameMatches(car.Name, catalogName);

        if (!supported)
        {
            Reset();
            return new DrsState(false, false);
        }

        if (brake > 0.25f) _brakeAbove += delta;
        else _brakeAbove = TimeSpan.Zero;

        if (_brakeAbove > BrakeOffDelay) _brakeLatch = true;
        if (brake <= 0.01f) _brakeLatch = false;

        if (throttle > 0.75f) _throttleAbove += delta;
        else _throttleAbove = TimeSpan.Zero;

        var threshold = car!.ThresholdKmh;
        var fastEnough = _active ? speedKmh >= threshold - 2f : speedKmh >= threshold;
        var noBrake = brake <= 0.01f;

        _active = fastEnough && noBrake && !_brakeLatch && _throttleAbove > ThrottleDelay;
        return new DrsState(true, _active);
    }

    public void Reset()
    {
        _throttleAbove = TimeSpan.Zero;
        _brakeAbove = TimeSpan.Zero;
        _brakeLatch = false;
        _active = false;
    }
}
