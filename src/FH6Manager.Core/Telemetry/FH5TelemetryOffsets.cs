namespace FH6Manager.Core.Telemetry;

/// <summary>
/// FH5 遥测包（UDP，324 字节，小端）字段偏移。
/// 与 FH6 的关键差异：FH5 没有 CarGroup，位置在 232–243、速度在 244；
/// FH6 的对应字段在 212–235（含 CarGroup）与 244/256。两套偏移不可互换。
/// FH5 在 309–323 还有扩展字段，这里不解析。
/// </summary>
public static class FH5TelemetryOffsets
{
    public const int PacketSize = 324;

    // Sled 段（FH5 官方布局）
    public const int IsRaceOn = 0;
    public const int TimestampMs = 4;
    public const int EngineMaxRpm = 8;
    public const int EngineIdleRpm = 12;
    public const int CurrentEngineRpm = 16;
    public const int AccelerationX = 20;
    public const int AccelerationY = 24;
    public const int AccelerationZ = 28;
    public const int VelocityX = 32;
    public const int VelocityY = 36;
    public const int VelocityZ = 40;
    public const int AngularVelocityX = 44;
    public const int AngularVelocityY = 48;
    public const int AngularVelocityZ = 52;
    public const int Yaw = 56;
    public const int Pitch = 60;
    public const int Roll = 64;
    public const int SuspensionTravelFrontLeft = 68;
    public const int SuspensionTravelFrontRight = 72;
    public const int SuspensionTravelRearLeft = 76;
    public const int SuspensionTravelRearRight = 80;
    public const int TireSlipRatioFrontLeft = 84;
    public const int TireSlipRatioFrontRight = 88;
    public const int TireSlipRatioRearLeft = 92;
    public const int TireSlipRatioRearRight = 96;
    public const int WheelRotationSpeedFrontLeft = 100;
    public const int WheelRotationSpeedFrontRight = 104;
    public const int WheelRotationSpeedRearLeft = 108;
    public const int WheelRotationSpeedRearRight = 112;

    // 车辆信息（FH5 无 CarGroup）
    public const int CarOrdinal = 212;
    public const int CarClass = 216;
    public const int CarPerformanceIndex = 220;
    public const int DrivetrainType = 224;
    public const int NumCylinders = 228;

    // 位置与仪表（FH6 在 232 放了 CarGroup，因此整体后移 12 字节）
    public const int PositionX = 232;
    public const int PositionY = 236;
    public const int PositionZ = 240;
    public const int Speed = 244;
    public const int Power = 248;
    public const int Torque = 252;
    public const int TireTempFrontLeft = 256;
    public const int TireTempFrontRight = 260;
    public const int TireTempRearLeft = 264;
    public const int TireTempRearRight = 268;
    public const int Boost = 272;
    public const int Fuel = 276;
    public const int DistanceTraveled = 280;
    public const int BestLap = 284;
    public const int LastLap = 288;
    public const int CurrentLap = 292;
    public const int RaceTime = 296;
    public const int LapNumber = 300;
    public const int RacePosition = 302;
    public const int Throttle = 303;
    public const int Brake = 304;
    public const int Clutch = 305;
    public const int Handbrake = 306;
    public const int Gear = 307;
    public const int Steer = 308;
}
