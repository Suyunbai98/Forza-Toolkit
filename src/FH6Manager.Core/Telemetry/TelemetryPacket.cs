using FH6Manager.Core.Save;

namespace FH6Manager.Core.Telemetry;

/// <summary>数据包完整性：长度与解析器预期不一致时为 Incomplete。</summary>
public enum TelemetryPacketStatus
{
    Complete,
    Incomplete,
}

/// <summary>一帧 Forza（FH6）遥测数据。所有单位与游戏发送值一致。</summary>
public struct TelemetryPacket
{
    /// <summary>解析该包的游戏；不同游戏不共用偏移。</summary>
    public GameTitle Game { get; init; }

    public TelemetryPacketStatus Status { get; init; }

    /// <summary>不完整时的可读原因。</summary>
    public string? ParseWarning { get; init; }


    public int IsRaceOn { get; init; }
    public uint TimestampMs { get; init; }

    public float EngineMaxRpm { get; init; }
    public float EngineIdleRpm { get; init; }
    public float CurrentEngineRpm { get; init; }

    public float AccelerationX { get; init; }
    public float AccelerationY { get; init; }
    public float AccelerationZ { get; init; }
    public float VelocityX { get; init; }
    public float VelocityY { get; init; }
    public float VelocityZ { get; init; }
    public float AngularVelocityX { get; init; }
    public float AngularVelocityY { get; init; }
    public float AngularVelocityZ { get; init; }

    public float Yaw { get; init; }
    public float Pitch { get; init; }
    public float Roll { get; init; }

    public float SuspensionTravelFrontLeft { get; init; }
    public float SuspensionTravelFrontRight { get; init; }
    public float SuspensionTravelRearLeft { get; init; }
    public float SuspensionTravelRearRight { get; init; }

    public float TireSlipRatioFrontLeft { get; init; }
    public float TireSlipRatioFrontRight { get; init; }
    public float TireSlipRatioRearLeft { get; init; }
    public float TireSlipRatioRearRight { get; init; }

    public float WheelRotationSpeedFrontLeft { get; init; }
    public float WheelRotationSpeedFrontRight { get; init; }
    public float WheelRotationSpeedRearLeft { get; init; }
    public float WheelRotationSpeedRearRight { get; init; }

    /// <summary>车号（游戏内部 CarOrdinal）。</summary>
    public int CarOrdinal { get; init; }
    public int CarClass { get; init; }
    public int CarPerformanceIndex { get; init; }
    /// <summary>0=FWD，1=RWD，2=AWD。</summary>
    public int DrivetrainType { get; init; }
    public int NumCylinders { get; init; }
    public int CarGroup { get; init; }

    /// <summary>世界坐标，单位米。</summary>
    public float PositionX { get; init; }
    public float PositionY { get; init; }
    public float PositionZ { get; init; }

    /// <summary>速度，单位 m/s。</summary>
    public float Speed { get; init; }
    /// <summary>功率，单位瓦特。</summary>
    public float Power { get; init; }
    /// <summary>扭矩，单位牛·米。</summary>
    public float Torque { get; init; }

    /// <summary>轮胎温度，游戏发送单位为华氏度。</summary>
    public float TireTempFrontLeft { get; init; }
    public float TireTempFrontRight { get; init; }
    public float TireTempRearLeft { get; init; }
    public float TireTempRearRight { get; init; }

    /// <summary>增压，单位 psi。</summary>
    public float Boost { get; init; }
    /// <summary>油量，0–1。</summary>
    public float Fuel { get; init; }
    public float DistanceTraveled { get; init; }
    /// <summary>单圈时间，单位秒；0 表示暂无。</summary>
    public float BestLap { get; init; }
    public float LastLap { get; init; }
    public float CurrentLap { get; init; }
    /// <summary>本次比赛总时间，单位秒。</summary>
    public float RaceTime { get; init; }

    public ushort LapNumber { get; init; }
    public byte RacePosition { get; init; }

    /// <summary>油门 0–255。</summary>
    public byte Throttle { get; init; }
    /// <summary>刹车 0–255。</summary>
    public byte Brake { get; init; }
    public byte Clutch { get; init; }
    public byte Handbrake { get; init; }
    /// <summary>比赛中 0=倒挡 R、1–7=前进挡位、11=换挡瞬间；非比赛时为 0（空挡 N）。</summary>
    public byte Gear { get; init; }
    /// <summary>转向 -127（左）…127（右）。</summary>
    public sbyte Steer { get; init; }

    public readonly bool IsComplete => Status == TelemetryPacketStatus.Complete;

    public readonly bool IsRaceActive => IsRaceOn != 0;

    /// <summary>换挡瞬间（游戏用 11 表示正在换挡）。</summary>
    public readonly bool IsShifting => Gear == 11;

    public readonly float SpeedKmh => Speed * 3.6f;

    public readonly float SpeedMph => Speed * 2.2369363f;

    public readonly float ThrottlePercent => Throttle / 255f * 100f;

    public readonly float BrakePercent => Brake / 255f * 100f;

    public readonly float SteerNormalized => Steer / 127f;

    public readonly float FuelPercent => Fuel * 100f;

    public static float FahrenheitToCelsius(float fahrenheit) => (fahrenheit - 32f) * 5f / 9f;
}
