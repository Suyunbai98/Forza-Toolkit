using System.Diagnostics;
using FH6Manager.App.Hud;
using FH6Manager.Core.Telemetry;
using Xunit;

namespace FH6Manager.App.Tests;

public sealed class HudTelemetryAdapterTests
{
    private static HudTelemetryAdapter Create(HudSettings settings, Func<long>? now = null) =>
        new(() => settings, now);

    private const long Frame60 = 1_000_000; // 任意非 0 起始 tick
    private static readonly long Step60 = Stopwatch.Frequency / 60;

    private static TelemetryPacket Racing(float speed = 0) => new()
    {
        IsRaceOn = 1,
        Speed = speed,
        EngineMaxRpm = 8000,
        CurrentEngineRpm = 4000,
    };

    [Fact]
    public void NoDataProducesNeutralFrame()
    {
        var settings = new HudSettings();
        var adapter = Create(settings);

        var frame = adapter.BuildFrame(default, hasData: false, stale: true);

        Assert.Equal(0, frame.Rpm);
        Assert.Equal("N", frame.Gear);
        Assert.Equal(0f, frame.SpeedKmh);
        Assert.False(frame.IsRacing);
        Assert.True(frame.Stale);
        Assert.Equal("KM/H", frame.SpeedUnit);
    }

    [Fact]
    public void SpeedConvertsByConfiguredUnit()
    {
        var settings = new HudSettings { Units = "kmh" };
        var kmh = Create(settings).BuildFrame(Racing(10), true, false);
        Assert.Equal(36f, kmh.SpeedKmh);
        Assert.Equal("KM/H", kmh.SpeedUnit);

        settings.Units = "mph";
        var mph = Create(settings).BuildFrame(Racing(10), true, false);
        Assert.Equal(22f, mph.SpeedKmh);
        Assert.Equal("MPH", mph.SpeedUnit);
    }

    [Fact]
    public void GearKeepsPreviousWhileShifting()
    {
        var adapter = Create(new HudSettings());

        Assert.Equal("N", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 11 }, true, false).Gear);
        Assert.Equal("3", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 3 }, true, false).Gear);
        Assert.Equal("3", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 11 }, true, false).Gear);
    }

    [Fact]
    public void GearZeroInRaceIsReverse()
    {
        var adapter = Create(new HudSettings());

        var reverse = adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 0 }, true, false);
        Assert.Equal("R", reverse.Gear);

        // 回到前进挡后，再进倒挡仍显示 R
        Assert.Equal("2", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 2 }, true, false).Gear);
        Assert.Equal("R", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 0 }, true, false).Gear);
    }

    [Fact]
    public void GearZeroOutsideRaceIsNeutral()
    {
        var adapter = Create(new HudSettings());

        // 先进入前进挡，随后切到非比赛/无数据：应显示 N。
        Assert.Equal("3", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 3 }, true, false).Gear);
        Assert.Equal("N", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 0, Gear = 0 }, true, false).Gear);
        Assert.Equal("3", adapter.BuildFrame(new TelemetryPacket { IsRaceOn = 1, Gear = 3 }, true, false).Gear);
        Assert.Equal("N", adapter.BuildFrame(default, hasData: false, stale: true).Gear);
    }

    [Fact]
    public void PowerUnitConvertsFromWatts()
    {
        var settings = new HudSettings { PowerUnit = "kW" };
        var kw = Create(settings).BuildFrame(new TelemetryPacket { Power = 100_000 }, true, false);
        Assert.Equal(100f, kw.PowerValue, 2);
        Assert.Equal("kW", kw.PowerUnit);

        settings.PowerUnit = "PS";
        var ps = Create(settings).BuildFrame(new TelemetryPacket { Power = 100_000 }, true, false);
        Assert.Equal(136f, ps.PowerValue);
        Assert.Equal("PS", ps.PowerUnit);

        settings.PowerUnit = "HP";
        var hp = Create(settings).BuildFrame(new TelemetryPacket { Power = 100_000 }, true, false);
        Assert.Equal(134f, hp.PowerValue);
        Assert.Equal("HP", hp.PowerUnit);
    }

    [Fact]
    public void ThrottleUsesExponentialSmoothing()
    {
        var settings = new HudSettings { ThrottleEma = 0.5 };
        long tick = Frame60;
        var adapter = Create(settings, () => tick);

        var first = adapter.BuildFrame(new TelemetryPacket { Throttle = 255 }, true, false);
        Assert.Equal(0.5f, first.Throttle, 3);

        tick += Step60;
        var second = adapter.BuildFrame(new TelemetryPacket { Throttle = 255 }, true, false);
        Assert.Equal(0.75f, second.Throttle, 3);
    }

    [Fact]
    public void EmaNormalizesByFrameInterval()
    {
        var settings = new HudSettings { ThrottleEma = 0.5 };

        // 30fps：一帧 dt=2/60，等效 alpha = 1-(0.5)^2 = 0.75 → 0.5 + 0.5*0.75 = 0.875
        long tick = Frame60;
        var adapter = Create(settings, () => tick);
        var first = adapter.BuildFrame(new TelemetryPacket { Throttle = 255 }, true, false);
        Assert.Equal(0.5f, first.Throttle, 3);

        tick += Step60 * 2;
        var second = adapter.BuildFrame(new TelemetryPacket { Throttle = 255 }, true, false);
        Assert.Equal(0.875f, second.Throttle, 3);
    }

    [Fact]
    public void ZeroEmaFollowsTargetImmediately()
    {
        var settings = new HudSettings { ThrottleEma = 0 };
        var frame = Create(settings).BuildFrame(new TelemetryPacket { Throttle = 255 }, true, false);
        Assert.Equal(1f, frame.Throttle, 3);
    }

    [Fact]
    public void SuspensionClampsToUnitRange()
    {
        var frame = Create(new HudSettings()).BuildSuspensionFrame(new TelemetryPacket
        {
            SuspensionTravelFrontLeft = -1,
            SuspensionTravelFrontRight = 0.5f,
            SuspensionTravelRearLeft = 2,
            SuspensionTravelRearRight = 0.25f,
        }, true);

        Assert.Equal(0f, frame.FrontLeft);
        Assert.Equal(0.5f, frame.FrontRight);
        Assert.Equal(1f, frame.RearLeft);
        Assert.Equal(0.25f, frame.RearRight);
    }

    [Fact]
    public void TireTemperatureConvertsBetweenCAndF()
    {
        var settings = new HudSettings();
        settings.Tire.Unit = "C";
        var celsius = Create(settings).BuildTireFrame(new TelemetryPacket
        {
            TireTempFrontLeft = 212,
            TireTempFrontRight = 32,
        }, true);
        Assert.Equal(100f, celsius.FrontLeft, 2);
        Assert.Equal(0f, celsius.FrontRight, 2);
        Assert.Equal("C", celsius.Unit);

        settings.Tire.Unit = "F";
        var fahrenheit = Create(settings).BuildTireFrame(new TelemetryPacket { TireTempFrontLeft = 212 }, true);
        Assert.Equal(212f, fahrenheit.FrontLeft, 2);
        Assert.Equal("F", fahrenheit.Unit);
    }

    [Fact]
    public void GForcePeakTracksInstantAndResets()
    {
        var adapter = Create(new HudSettings { GForceEma = 0.35 });

        var first = adapter.BuildGForceFrame(new TelemetryPacket { IsRaceOn = 1, AccelerationX = 9.80665f }, true);
        Assert.Equal(1f, first.MaxG, 3);

        adapter.ResetGForcePeak();

        var second = adapter.BuildGForceFrame(new TelemetryPacket { IsRaceOn = 1, AccelerationX = 4.903325f }, true);
        Assert.Equal(0.5f, second.MaxG, 3);
    }

    [Fact]
    public void GForcePeakIgnoresNonRaceAndExtremeSpikes()
    {
        var adapter = Create(new HudSettings { GForceEma = 0.35 });

        // 非比赛状态不更新 MAX G
        var nonRace = adapter.BuildGForceFrame(
            new TelemetryPacket { IsRaceOn = 0, AccelerationX = 9.80665f }, true);
        Assert.Equal(0f, nonRace.MaxG, 3);

        // 比赛中但 20G 的异常尖峰被忽略
        var spike = adapter.BuildGForceFrame(
            new TelemetryPacket { IsRaceOn = 1, AccelerationX = 20f * 9.80665f }, true);
        Assert.Equal(0f, spike.MaxG, 3);

        // 正常 1G 计入
        var normal = adapter.BuildGForceFrame(
            new TelemetryPacket { IsRaceOn = 1, AccelerationX = 9.80665f }, true);
        Assert.Equal(1f, normal.MaxG, 3);

        // 阈值以内的高 G 仍计入（14G < 15G）
        var high = adapter.BuildGForceFrame(
            new TelemetryPacket { IsRaceOn = 1, AccelerationX = 14f * 9.80665f }, true);
        Assert.Equal(14f, high.MaxG, 2);
    }

    [Fact]
    public void FrameValuesAreQuantizedForRedrawStability()
    {
        var settings = new HudSettings { RpmEma = 0.5, ThrottleEma = 0.5, GForceEma = 0.5 };
        long tick = Frame60;
        var adapter = Create(settings, () => tick);

        var frame = adapter.BuildFrame(new TelemetryPacket
        {
            IsRaceOn = 1, EngineMaxRpm = 3, CurrentEngineRpm = 1,
            Throttle = 100, Brake = 50, Clutch = 30, Handbrake = 20,
        }, true, false);

        Assert.Equal(MathF.Round(frame.RpmRatio * 500f) / 500f, frame.RpmRatio, 5);
        Assert.Equal(MathF.Round(frame.Throttle * 200f) / 200f, frame.Throttle, 5);
        Assert.Equal(MathF.Round(frame.Brake * 200f) / 200f, frame.Brake, 5);

        tick += Step60;
        var g = adapter.BuildGForceFrame(new TelemetryPacket { IsRaceOn = 1, AccelerationX = 1f }, true);
        Assert.Equal(MathF.Round(g.Lateral * 100f) / 100f, g.Lateral, 5);
        Assert.Equal(MathF.Round(g.CurrentG * 100f) / 100f, g.CurrentG, 5);
        Assert.Equal(MathF.Round(g.MaxG * 100f) / 100f, g.MaxG, 5);

        var tire = adapter.BuildTireFrame(new TelemetryPacket
        {
            TireTempFrontLeft = 100f, TireSlipRatioFrontLeft = 0.333f,
        }, true);
        Assert.Equal(MathF.Round(tire.FrontLeft * 2f) / 2f, tire.FrontLeft, 5);
        Assert.Equal(MathF.Round(tire.SlipFrontLeft * 100f) / 100f, tire.SlipFrontLeft, 5);

        var susp = adapter.BuildSuspensionFrame(new TelemetryPacket { SuspensionTravelFrontLeft = 0.333f }, true);
        Assert.Equal(MathF.Round(susp.FrontLeft * 100f) / 100f, susp.FrontLeft, 5);
    }

    [Fact]
    public void NonFiniteSamplesDoNotPoisonEmaState()
    {
        var settings = new HudSettings { ThrottleEma = 0.5, RpmEma = 0.5, GForceEma = 0.5 };
        long tick = Frame60;
        var adapter = Create(settings, () => tick);

        var first = adapter.BuildFrame(new TelemetryPacket
        {
            IsRaceOn = 1, CurrentEngineRpm = 8000, EngineMaxRpm = 8000, Throttle = 255,
        }, true, false);
        Assert.True(float.IsFinite(first.RpmRatio));

        // 单帧 NaN / Infinity：不得把平滑状态污染成 NaN。
        tick += Step60;
        var bad = adapter.BuildFrame(new TelemetryPacket
        {
            IsRaceOn = 1, CurrentEngineRpm = float.NaN, EngineMaxRpm = float.NaN, Throttle = 255,
            Speed = float.NaN, Power = float.PositiveInfinity, Torque = float.NaN, Boost = float.NegativeInfinity,
        }, true, false);
        Assert.True(float.IsFinite(bad.RpmRatio));
        Assert.True(float.IsFinite(bad.Throttle));
        Assert.Equal(0, bad.Rpm);
        Assert.Equal(0f, bad.SpeedKmh);
        Assert.Equal(0f, bad.PowerValue);
        Assert.Equal(0f, bad.TorqueValue);
        Assert.Equal(0f, bad.BoostBar);

        // 随后的有效帧应能继续平滑（0.5 → 0.75），而不是卡死。
        tick += Step60;
        var good = adapter.BuildFrame(new TelemetryPacket
        {
            IsRaceOn = 1, CurrentEngineRpm = 8000, EngineMaxRpm = 8000,
        }, true, false);
        Assert.Equal(0.75f, good.RpmRatio, 2);

        tick += Step60;
        var gBad = adapter.BuildGForceFrame(new TelemetryPacket
        {
            IsRaceOn = 1, AccelerationX = float.NaN, AccelerationZ = float.PositiveInfinity,
        }, true);
        Assert.True(float.IsFinite(gBad.Lateral));
        Assert.True(float.IsFinite(gBad.Longitudinal));
        Assert.True(float.IsFinite(gBad.CurrentG));
        Assert.True(float.IsFinite(gBad.MaxG));

        tick += Step60;
        var gGood = adapter.BuildGForceFrame(new TelemetryPacket { IsRaceOn = 1, AccelerationX = 9.80665f }, true);
        Assert.True(float.IsFinite(gGood.MaxG));
        Assert.Equal(1f, gGood.MaxG, 3);
    }

    [Fact]
    public void NullCatalogStillBuildsFrame()
    {
        var adapter = Create(new HudSettings());
        adapter.SetCatalog(null);

        var frame = adapter.BuildFrame(Racing(20), true, false);

        Assert.False(frame.DrsSupported);
        Assert.False(frame.DrsActive);
    }
}
