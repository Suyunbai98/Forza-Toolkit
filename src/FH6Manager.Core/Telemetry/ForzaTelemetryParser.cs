using System.Buffers.Binary;

namespace FH6Manager.Core.Telemetry;

/// <summary>Forza 遥测 UDP 包解析（FH6/FH5 通用 324 字节格式）。</summary>
public static class ForzaTelemetryParser
{
    public static bool TryParse(ReadOnlySpan<byte> datagram, out ForzaTelemetryPacket packet)
    {
        if (datagram.Length < ForzaTelemetryOffsets.PacketSize)
        {
            packet = default;
            return false;
        }

        packet = new ForzaTelemetryPacket
        {
            IsRaceOn = Int32(datagram, ForzaTelemetryOffsets.IsRaceOn),
            TimestampMs = UInt32(datagram, ForzaTelemetryOffsets.TimestampMs),

            EngineMaxRpm = Single(datagram, ForzaTelemetryOffsets.EngineMaxRpm),
            EngineIdleRpm = Single(datagram, ForzaTelemetryOffsets.EngineIdleRpm),
            CurrentEngineRpm = Single(datagram, ForzaTelemetryOffsets.CurrentEngineRpm),

            AccelerationX = Single(datagram, ForzaTelemetryOffsets.AccelerationX),
            AccelerationY = Single(datagram, ForzaTelemetryOffsets.AccelerationY),
            AccelerationZ = Single(datagram, ForzaTelemetryOffsets.AccelerationZ),
            VelocityX = Single(datagram, ForzaTelemetryOffsets.VelocityX),
            VelocityY = Single(datagram, ForzaTelemetryOffsets.VelocityY),
            VelocityZ = Single(datagram, ForzaTelemetryOffsets.VelocityZ),
            AngularVelocityX = Single(datagram, ForzaTelemetryOffsets.AngularVelocityX),
            AngularVelocityY = Single(datagram, ForzaTelemetryOffsets.AngularVelocityY),
            AngularVelocityZ = Single(datagram, ForzaTelemetryOffsets.AngularVelocityZ),

            Yaw = Single(datagram, ForzaTelemetryOffsets.Yaw),
            Pitch = Single(datagram, ForzaTelemetryOffsets.Pitch),
            Roll = Single(datagram, ForzaTelemetryOffsets.Roll),

            SuspensionTravelFrontLeft = Single(datagram, ForzaTelemetryOffsets.SuspensionTravelFrontLeft),
            SuspensionTravelFrontRight = Single(datagram, ForzaTelemetryOffsets.SuspensionTravelFrontRight),
            SuspensionTravelRearLeft = Single(datagram, ForzaTelemetryOffsets.SuspensionTravelRearLeft),
            SuspensionTravelRearRight = Single(datagram, ForzaTelemetryOffsets.SuspensionTravelRearRight),

            TireSlipRatioFrontLeft = Single(datagram, ForzaTelemetryOffsets.TireSlipRatioFrontLeft),
            TireSlipRatioFrontRight = Single(datagram, ForzaTelemetryOffsets.TireSlipRatioFrontRight),
            TireSlipRatioRearLeft = Single(datagram, ForzaTelemetryOffsets.TireSlipRatioRearLeft),
            TireSlipRatioRearRight = Single(datagram, ForzaTelemetryOffsets.TireSlipRatioRearRight),

            WheelRotationSpeedFrontLeft = Single(datagram, ForzaTelemetryOffsets.WheelRotationSpeedFrontLeft),
            WheelRotationSpeedFrontRight = Single(datagram, ForzaTelemetryOffsets.WheelRotationSpeedFrontRight),
            WheelRotationSpeedRearLeft = Single(datagram, ForzaTelemetryOffsets.WheelRotationSpeedRearLeft),
            WheelRotationSpeedRearRight = Single(datagram, ForzaTelemetryOffsets.WheelRotationSpeedRearRight),

            CarOrdinal = Int32(datagram, ForzaTelemetryOffsets.CarOrdinal),
            CarClass = Int32(datagram, ForzaTelemetryOffsets.CarClass),
            CarPerformanceIndex = Int32(datagram, ForzaTelemetryOffsets.CarPerformanceIndex),
            DrivetrainType = Int32(datagram, ForzaTelemetryOffsets.DrivetrainType),
            NumCylinders = Int32(datagram, ForzaTelemetryOffsets.NumCylinders),
            CarGroup = Int32(datagram, ForzaTelemetryOffsets.CarGroup),

            PositionX = Single(datagram, ForzaTelemetryOffsets.PositionX),
            PositionY = Single(datagram, ForzaTelemetryOffsets.PositionY),
            PositionZ = Single(datagram, ForzaTelemetryOffsets.PositionZ),

            Speed = Single(datagram, ForzaTelemetryOffsets.Speed),
            Power = Single(datagram, ForzaTelemetryOffsets.Power),
            Torque = Single(datagram, ForzaTelemetryOffsets.Torque),

            TireTempFrontLeft = Single(datagram, ForzaTelemetryOffsets.TireTempFrontLeft),
            TireTempFrontRight = Single(datagram, ForzaTelemetryOffsets.TireTempFrontRight),
            TireTempRearLeft = Single(datagram, ForzaTelemetryOffsets.TireTempRearLeft),
            TireTempRearRight = Single(datagram, ForzaTelemetryOffsets.TireTempRearRight),

            Boost = Single(datagram, ForzaTelemetryOffsets.Boost),
            Fuel = Single(datagram, ForzaTelemetryOffsets.Fuel),
            DistanceTraveled = Single(datagram, ForzaTelemetryOffsets.DistanceTraveled),
            BestLap = Single(datagram, ForzaTelemetryOffsets.BestLap),
            LastLap = Single(datagram, ForzaTelemetryOffsets.LastLap),
            CurrentLap = Single(datagram, ForzaTelemetryOffsets.CurrentLap),
            RaceTime = Single(datagram, ForzaTelemetryOffsets.RaceTime),

            LapNumber = BinaryPrimitives.ReadUInt16LittleEndian(datagram[ForzaTelemetryOffsets.LapNumber..]),
            RacePosition = datagram[ForzaTelemetryOffsets.RacePosition],
            Throttle = datagram[ForzaTelemetryOffsets.Throttle],
            Brake = datagram[ForzaTelemetryOffsets.Brake],
            Clutch = datagram[ForzaTelemetryOffsets.Clutch],
            Handbrake = datagram[ForzaTelemetryOffsets.Handbrake],
            Gear = datagram[ForzaTelemetryOffsets.Gear],
            Steer = (sbyte)datagram[ForzaTelemetryOffsets.Steer],
        };

        return true;
    }

    private static float Single(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(data[offset..]);

    private static int Int32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);

    private static uint UInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
