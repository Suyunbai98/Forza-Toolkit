using System.Buffers.Binary;
using FH6Manager.Core.Save;

namespace FH6Manager.Core.Telemetry;

/// <summary>FH5 遥测包解析（324 字节）。只使用 FH5 偏移，不与 FH6 混用。</summary>
public sealed class FH5TelemetryParser : ITelemetryParser
{
    public GameTitle Game => GameTitle.FH5;

    public int PacketSize => FH5TelemetryOffsets.PacketSize;

    public bool TryParse(ReadOnlySpan<byte> datagram, out TelemetryPacket packet, out string? error)
    {
        packet = default;

        if (datagram.Length < PacketSize)
        {
            error = $"数据包长度 {datagram.Length}，小于 FH5 预期的 {PacketSize} 字节";
            return false;
        }

        error = null;
        var incomplete = datagram.Length != PacketSize;

        packet = new TelemetryPacket
        {
            Game = GameTitle.FH5,
            Status = incomplete ? TelemetryPacketStatus.Incomplete : TelemetryPacketStatus.Complete,
            ParseWarning = incomplete
                ? $"数据包长度 {datagram.Length}，预期 {PacketSize}，多余字节已忽略"
                : null,

            IsRaceOn = Int32(datagram, FH5TelemetryOffsets.IsRaceOn),
            TimestampMs = UInt32(datagram, FH5TelemetryOffsets.TimestampMs),

            EngineMaxRpm = Single(datagram, FH5TelemetryOffsets.EngineMaxRpm),
            EngineIdleRpm = Single(datagram, FH5TelemetryOffsets.EngineIdleRpm),
            CurrentEngineRpm = Single(datagram, FH5TelemetryOffsets.CurrentEngineRpm),

            AccelerationX = Single(datagram, FH5TelemetryOffsets.AccelerationX),
            AccelerationY = Single(datagram, FH5TelemetryOffsets.AccelerationY),
            AccelerationZ = Single(datagram, FH5TelemetryOffsets.AccelerationZ),
            VelocityX = Single(datagram, FH5TelemetryOffsets.VelocityX),
            VelocityY = Single(datagram, FH5TelemetryOffsets.VelocityY),
            VelocityZ = Single(datagram, FH5TelemetryOffsets.VelocityZ),
            AngularVelocityX = Single(datagram, FH5TelemetryOffsets.AngularVelocityX),
            AngularVelocityY = Single(datagram, FH5TelemetryOffsets.AngularVelocityY),
            AngularVelocityZ = Single(datagram, FH5TelemetryOffsets.AngularVelocityZ),

            Yaw = Single(datagram, FH5TelemetryOffsets.Yaw),
            Pitch = Single(datagram, FH5TelemetryOffsets.Pitch),
            Roll = Single(datagram, FH5TelemetryOffsets.Roll),

            SuspensionTravelFrontLeft = Single(datagram, FH5TelemetryOffsets.SuspensionTravelFrontLeft),
            SuspensionTravelFrontRight = Single(datagram, FH5TelemetryOffsets.SuspensionTravelFrontRight),
            SuspensionTravelRearLeft = Single(datagram, FH5TelemetryOffsets.SuspensionTravelRearLeft),
            SuspensionTravelRearRight = Single(datagram, FH5TelemetryOffsets.SuspensionTravelRearRight),

            TireSlipRatioFrontLeft = Single(datagram, FH5TelemetryOffsets.TireSlipRatioFrontLeft),
            TireSlipRatioFrontRight = Single(datagram, FH5TelemetryOffsets.TireSlipRatioFrontRight),
            TireSlipRatioRearLeft = Single(datagram, FH5TelemetryOffsets.TireSlipRatioRearLeft),
            TireSlipRatioRearRight = Single(datagram, FH5TelemetryOffsets.TireSlipRatioRearRight),

            WheelRotationSpeedFrontLeft = Single(datagram, FH5TelemetryOffsets.WheelRotationSpeedFrontLeft),
            WheelRotationSpeedFrontRight = Single(datagram, FH5TelemetryOffsets.WheelRotationSpeedFrontRight),
            WheelRotationSpeedRearLeft = Single(datagram, FH5TelemetryOffsets.WheelRotationSpeedRearLeft),
            WheelRotationSpeedRearRight = Single(datagram, FH5TelemetryOffsets.WheelRotationSpeedRearRight),

            CarOrdinal = Int32(datagram, FH5TelemetryOffsets.CarOrdinal),
            CarClass = Int32(datagram, FH5TelemetryOffsets.CarClass),
            CarPerformanceIndex = Int32(datagram, FH5TelemetryOffsets.CarPerformanceIndex),
            DrivetrainType = Int32(datagram, FH5TelemetryOffsets.DrivetrainType),
            NumCylinders = Int32(datagram, FH5TelemetryOffsets.NumCylinders),
            CarGroup = 0,

            PositionX = Single(datagram, FH5TelemetryOffsets.PositionX),
            PositionY = Single(datagram, FH5TelemetryOffsets.PositionY),
            PositionZ = Single(datagram, FH5TelemetryOffsets.PositionZ),

            Speed = Single(datagram, FH5TelemetryOffsets.Speed),
            Power = Single(datagram, FH5TelemetryOffsets.Power),
            Torque = Single(datagram, FH5TelemetryOffsets.Torque),

            TireTempFrontLeft = Single(datagram, FH5TelemetryOffsets.TireTempFrontLeft),
            TireTempFrontRight = Single(datagram, FH5TelemetryOffsets.TireTempFrontRight),
            TireTempRearLeft = Single(datagram, FH5TelemetryOffsets.TireTempRearLeft),
            TireTempRearRight = Single(datagram, FH5TelemetryOffsets.TireTempRearRight),

            Boost = Single(datagram, FH5TelemetryOffsets.Boost),
            Fuel = Single(datagram, FH5TelemetryOffsets.Fuel),
            DistanceTraveled = Single(datagram, FH5TelemetryOffsets.DistanceTraveled),
            BestLap = Single(datagram, FH5TelemetryOffsets.BestLap),
            LastLap = Single(datagram, FH5TelemetryOffsets.LastLap),
            CurrentLap = Single(datagram, FH5TelemetryOffsets.CurrentLap),
            RaceTime = Single(datagram, FH5TelemetryOffsets.RaceTime),

            LapNumber = BinaryPrimitives.ReadUInt16LittleEndian(datagram[FH5TelemetryOffsets.LapNumber..]),
            RacePosition = datagram[FH5TelemetryOffsets.RacePosition],
            Throttle = datagram[FH5TelemetryOffsets.Throttle],
            Brake = datagram[FH5TelemetryOffsets.Brake],
            Clutch = datagram[FH5TelemetryOffsets.Clutch],
            Handbrake = datagram[FH5TelemetryOffsets.Handbrake],
            Gear = datagram[FH5TelemetryOffsets.Gear],
            Steer = (sbyte)datagram[FH5TelemetryOffsets.Steer],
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
