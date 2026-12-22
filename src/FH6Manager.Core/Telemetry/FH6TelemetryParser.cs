using System.Buffers.Binary;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Telemetry;

/// <summary>FH6 遥测包解析（324 字节）。只使用 FH6 偏移，不与 FH5 混用。</summary>
public sealed class FH6TelemetryParser : ITelemetryParser
{
    public GameTitle Game => GameTitle.FH6;

    public int PacketSize => FH6TelemetryOffsets.PacketSize;

    public bool TryParse(ReadOnlySpan<byte> datagram, out TelemetryPacket packet, out string? error)
    {
        packet = default;

        if (datagram.Length < PacketSize)
        {
            error = $"数据包长度 {datagram.Length}，小于 FH6 预期的 {PacketSize} 字节";
            return false;
        }

        error = null;
        var incomplete = datagram.Length != PacketSize;

        packet = new TelemetryPacket
        {
            Game = GameTitle.FH6,
            Status = incomplete ? TelemetryPacketStatus.Incomplete : TelemetryPacketStatus.Complete,
            ParseWarning = incomplete
                ? $"数据包长度 {datagram.Length}，预期 {PacketSize}，多余字节已忽略"
                : null,

            IsRaceOn = Int32(datagram, FH6TelemetryOffsets.IsRaceOn),
            TimestampMs = UInt32(datagram, FH6TelemetryOffsets.TimestampMs),

            EngineMaxRpm = Single(datagram, FH6TelemetryOffsets.EngineMaxRpm),
            EngineIdleRpm = Single(datagram, FH6TelemetryOffsets.EngineIdleRpm),
            CurrentEngineRpm = Single(datagram, FH6TelemetryOffsets.CurrentEngineRpm),

            AccelerationX = Single(datagram, FH6TelemetryOffsets.AccelerationX),
            AccelerationY = Single(datagram, FH6TelemetryOffsets.AccelerationY),
            AccelerationZ = Single(datagram, FH6TelemetryOffsets.AccelerationZ),
            VelocityX = Single(datagram, FH6TelemetryOffsets.VelocityX),
            VelocityY = Single(datagram, FH6TelemetryOffsets.VelocityY),
            VelocityZ = Single(datagram, FH6TelemetryOffsets.VelocityZ),
            AngularVelocityX = Single(datagram, FH6TelemetryOffsets.AngularVelocityX),
            AngularVelocityY = Single(datagram, FH6TelemetryOffsets.AngularVelocityY),
            AngularVelocityZ = Single(datagram, FH6TelemetryOffsets.AngularVelocityZ),

            Yaw = Single(datagram, FH6TelemetryOffsets.Yaw),
            Pitch = Single(datagram, FH6TelemetryOffsets.Pitch),
            Roll = Single(datagram, FH6TelemetryOffsets.Roll),

            SuspensionTravelFrontLeft = Single(datagram, FH6TelemetryOffsets.SuspensionTravelFrontLeft),
            SuspensionTravelFrontRight = Single(datagram, FH6TelemetryOffsets.SuspensionTravelFrontRight),
            SuspensionTravelRearLeft = Single(datagram, FH6TelemetryOffsets.SuspensionTravelRearLeft),
            SuspensionTravelRearRight = Single(datagram, FH6TelemetryOffsets.SuspensionTravelRearRight),

            TireSlipRatioFrontLeft = Single(datagram, FH6TelemetryOffsets.TireSlipRatioFrontLeft),
            TireSlipRatioFrontRight = Single(datagram, FH6TelemetryOffsets.TireSlipRatioFrontRight),
            TireSlipRatioRearLeft = Single(datagram, FH6TelemetryOffsets.TireSlipRatioRearLeft),
            TireSlipRatioRearRight = Single(datagram, FH6TelemetryOffsets.TireSlipRatioRearRight),

            WheelRotationSpeedFrontLeft = Single(datagram, FH6TelemetryOffsets.WheelRotationSpeedFrontLeft),
            WheelRotationSpeedFrontRight = Single(datagram, FH6TelemetryOffsets.WheelRotationSpeedFrontRight),
            WheelRotationSpeedRearLeft = Single(datagram, FH6TelemetryOffsets.WheelRotationSpeedRearLeft),
            WheelRotationSpeedRearRight = Single(datagram, FH6TelemetryOffsets.WheelRotationSpeedRearRight),

            CarOrdinal = Int32(datagram, FH6TelemetryOffsets.CarOrdinal),
            CarClass = Int32(datagram, FH6TelemetryOffsets.CarClass),
            CarPerformanceIndex = Int32(datagram, FH6TelemetryOffsets.CarPerformanceIndex),
            DrivetrainType = Int32(datagram, FH6TelemetryOffsets.DrivetrainType),
            NumCylinders = Int32(datagram, FH6TelemetryOffsets.NumCylinders),
            CarGroup = Int32(datagram, FH6TelemetryOffsets.CarGroup),

            PositionX = Single(datagram, FH6TelemetryOffsets.PositionX),
            PositionY = Single(datagram, FH6TelemetryOffsets.PositionY),
            PositionZ = Single(datagram, FH6TelemetryOffsets.PositionZ),

            Speed = Single(datagram, FH6TelemetryOffsets.Speed),
            Power = Single(datagram, FH6TelemetryOffsets.Power),
            Torque = Single(datagram, FH6TelemetryOffsets.Torque),

            TireTempFrontLeft = Single(datagram, FH6TelemetryOffsets.TireTempFrontLeft),
            TireTempFrontRight = Single(datagram, FH6TelemetryOffsets.TireTempFrontRight),
            TireTempRearLeft = Single(datagram, FH6TelemetryOffsets.TireTempRearLeft),
            TireTempRearRight = Single(datagram, FH6TelemetryOffsets.TireTempRearRight),

            Boost = Single(datagram, FH6TelemetryOffsets.Boost),
            Fuel = Single(datagram, FH6TelemetryOffsets.Fuel),
            DistanceTraveled = Single(datagram, FH6TelemetryOffsets.DistanceTraveled),
            BestLap = Single(datagram, FH6TelemetryOffsets.BestLap),
            LastLap = Single(datagram, FH6TelemetryOffsets.LastLap),
            CurrentLap = Single(datagram, FH6TelemetryOffsets.CurrentLap),
            RaceTime = Single(datagram, FH6TelemetryOffsets.RaceTime),

            LapNumber = BinaryPrimitives.ReadUInt16LittleEndian(datagram[FH6TelemetryOffsets.LapNumber..]),
            RacePosition = datagram[FH6TelemetryOffsets.RacePosition],
            Throttle = datagram[FH6TelemetryOffsets.Throttle],
            Brake = datagram[FH6TelemetryOffsets.Brake],
            Clutch = datagram[FH6TelemetryOffsets.Clutch],
            Handbrake = datagram[FH6TelemetryOffsets.Handbrake],
            Gear = datagram[FH6TelemetryOffsets.Gear],
            Steer = (sbyte)datagram[FH6TelemetryOffsets.Steer],
        };

        return true;
    }

    private static float Single(ReadOnlySpan<byte> data, int offset)
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);
        return float.IsFinite(value) ? value : 0f;
    }

    private static int Int32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static uint UInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
