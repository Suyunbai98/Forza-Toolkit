namespace FH6Manager.Core.Telemetry;

/// <summary>
/// FH6 遥测包（UDP，324 字节，小端）字段偏移。
/// 与 FH5 的差异：车辆信息段位于 212–235（FH5 为 148–171），
/// 仪表段整体后移 12 字节（位置从 244 开始），末尾没有 FH5 的辅助线扩展。
/// 偏移经实机抓包逐字段验证。
/// </summary>
public static class ForzaTelemetryOffsets
{
    public const int PacketSize = 324;

    // 车辆状态（Sled）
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

    // FH6 新增的 64 字节块（148–211），含义待逆向，解析时跳过。

    // 车辆信息（FH6 偏移）
    public const int CarOrdinal = 212;
    public const int CarClass = 216;
    public const int CarPerformanceIndex = 220;
    public const int DrivetrainType = 224;
    public const int NumCylinders = 228;
    public const int CarGroup = 232;

    // 仪表（Dash）
    public const int PositionX = 244;
    public const int PositionY = 248;
    public const int PositionZ = 252;
    public const int Speed = 256;
    public const int Power = 260;
    public const int Torque = 264;
    public const int TireTempFrontLeft = 268;
    public const int TireTempFrontRight = 272;
    public const int TireTempRearLeft = 276;
    public const int TireTempRearRight = 280;
    public const int Boost = 284;
    public const int Fuel = 288;
    public const int DistanceTraveled = 292;
    public const int BestLap = 296;
    public const int LastLap = 300;
    public const int CurrentLap = 304;
    public const int RaceTime = 308;
    public const int LapNumber = 312;
    public const int RacePosition = 314;
    public const int Throttle = 315;
    public const int Brake = 316;
    public const int Clutch = 317;
    public const int Handbrake = 318;
    public const int Gear = 319;
    public const int Steer = 320;
}
