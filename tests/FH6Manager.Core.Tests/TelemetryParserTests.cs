using System.Buffers.Binary;
using FH6Manager.Core.Save;
using FH6Manager.Core.Telemetry;
using Xunit;

namespace FH6Manager.Core.Tests;

public sealed class TelemetryParserTests
{
    // 实机抓包样本：均为 324 字节 FH6 遥测包
    private const string HighSpeedHex =
        "010000006cf86c00fb3f1c46f8ff4744f66c11461c015841d6fa8fbf4c22144178dc05c0801e0bbeff9284422164dfbc3efba33e70ded43c974d3ec0" +
        "730674bd7c7610bd1ac10d3f9bd7fd3e7f48463f7d913f3fa169fb3d71ab343e155a3e3c8d0ee63ec44e4743bee346432aba3643eb173d4300000000" +
        "00000000000000000000000000000000000000000000000000000000000000000000000000000000000000008a40343e73513f3e519d523e463b6c3e" +
        "a7c15b3e4a92833e45f3523eac4d013ff4ef4c3ce8f7e23b10a6583cb09e353c3c10000006000000d903000002000000060000000d00000000000000" +
        "000000007ec578c5d7089843436488c5f5a384425c736949ee6b754460002543cde4214388332f4388332f434a30e8410000803f0000000000000000" +
        "0000000000000000e5df4d42000000ff0000000300000000";

    private const string BrakingHex =
        "010000008eb46f00fb3f1c46f8ff4744646a4945387a5f3f60340040bbdc86c100e40bbc00a77bbc93f26c4165d292bdaf45883b6ccfca3c29242e40" +
        "c2d6e6bd226686bc25bef43e0201193fa1a33a3f92c93e3f74dea1bf4c48efbf068702bf722910bf16671642346008420c2713424bea114200000000" +
        "00000000000000000000000000000000000000000000000000000000000000000000000000000000000000003373c1ba03a85dbb9bb0073b2438633b" +
        "7bdea13f6648ef3f4d87023f252a103fc0ddaa3bea25893c10e81b3cc88b313c3c10000006000000d903000002000000060000000d00000000000000" +
        "00000000a9cd24c540fc7e436cc9f4c59df26c4183ea58c6648324c297014c4397d352434b3342434b334243186630c10000803f0000000000000000" +
        "000000000000000047f9664300000000ff00000100000000";

    private const string InactiveHex =
        "0000000007bb6f0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000";

    private const string ShiftingHex =
        "0100000023e17100fb3f1c46f8ff4744e3c31146e742b4c06cea55bfde8f8741ae5e4d3f2af1bdbed83f0c42d22ac03c20a4cfbd3ed410bc984946c0" +
        "f9d322bc121527bb9954a03e5ea9ac3edad03f3ff2b6423ffcadb73e4053733edd9cce3e37cfc93e87c2d442202cd3420d89c64238a0c64200000000" +
        "00000000000000000000000000000000000000000000000000000000000000000000000000000000000000002a8807be6bdf02beb40031be5d6e25be" +
        "16c8c33ecf248a3efdc4e03e5d1ada3e46c92ebcd8c508bc38e9363c7008463c3c10000006000000d903000002000000060000000d00000000000000" +
        "00000000b3b8ecc4d524c443b45052c33f4b0c42193053c8c2b55cc3706b1543d9d1164322c1254322c12543c4f9e7410000803f0000000000000000" +
        "000000000000000030a57843000000ff0000000b01000000";

    private static TelemetryPacket ParseFh6(string hex)
    {
        Assert.True(TelemetryParsers.FH6.TryParse(Convert.FromHexString(hex), out var packet, out var error));
        Assert.Null(error);
        return packet;
    }

    private static byte[] BuildFh5Packet()
    {
        var data = new byte[FH5TelemetryOffsets.PacketSize];

        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.IsRaceOn), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.TimestampMs), 123);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.EngineMaxRpm), 8000);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.EngineIdleRpm), 1000);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.CurrentEngineRpm), 4000);

        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.CarOrdinal), 1234);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.CarClass), 3);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.CarPerformanceIndex), 700);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.DrivetrainType), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH5TelemetryOffsets.NumCylinders), 8);

        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.PositionX), 1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.PositionY), 2);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.PositionZ), 3);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.Speed), 50);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.Power), 100_000);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.Torque), 300);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.TireTempFrontLeft), 212);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.Boost), 20);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.Fuel), 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH5TelemetryOffsets.RaceTime), 12.5f);

        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(FH5TelemetryOffsets.LapNumber), 5);
        data[FH5TelemetryOffsets.RacePosition] = 2;
        data[FH5TelemetryOffsets.Throttle] = 128;
        data[FH5TelemetryOffsets.Brake] = 64;
        data[FH5TelemetryOffsets.Clutch] = 10;
        data[FH5TelemetryOffsets.Gear] = 4;
        data[FH5TelemetryOffsets.Steer] = unchecked((byte)(sbyte)-10);

        return data;
    }

    [Fact]
    public void ParsesHighSpeedSample()
    {
        var packet = ParseFh6(HighSpeedHex);

        Assert.Equal(GameTitle.FH6, packet.Game);
        Assert.Equal(TelemetryPacketStatus.Complete, packet.Status);
        Assert.True(packet.IsComplete);
        Assert.True(packet.IsRaceActive);
        Assert.Equal(7141484u, packet.TimestampMs);
        Assert.Equal(1, packet.IsRaceOn);

        Assert.Equal(9307.24, packet.CurrentEngineRpm, 2);
        Assert.Equal(66.32, packet.Speed, 2);
        Assert.Equal(238.75, packet.SpeedKmh, 2);

        Assert.Equal(4156, packet.CarOrdinal);
        Assert.Equal(6, packet.CarClass);
        Assert.Equal(985, packet.CarPerformanceIndex);
        Assert.Equal(2, packet.DrivetrainType);
        Assert.Equal(6, packet.NumCylinders);

        Assert.Equal(-3980.34, packet.PositionX, 2);
        Assert.Equal(304.07, packet.PositionY, 2);
        Assert.Equal(-4364.53, packet.PositionZ, 2);

        Assert.Equal(255, packet.Throttle);
        Assert.Equal(0, packet.Brake);
        Assert.Equal(3, packet.Gear);
        Assert.Equal(0, packet.Steer);

        Assert.Equal(165.0, packet.TireTempFrontLeft, 1);
        Assert.Equal(29.02, packet.Boost, 2);
        Assert.Equal(1.0, packet.Fuel, 3);
        Assert.Equal(51.47, packet.RaceTime, 2);
        Assert.Equal(0, packet.LapNumber);
        Assert.Equal(0, packet.RacePosition);
    }

    [Fact]
    public void ParsesBrakingSample()
    {
        var packet = ParseFh6(BrakingHex);

        Assert.True(packet.IsRaceActive);
        Assert.Equal(1, packet.Gear);
        Assert.Equal(0, packet.Throttle);
        Assert.Equal(255, packet.Brake);
        Assert.Equal(14.81, packet.Speed, 2);
        Assert.Equal(3222.65, packet.CurrentEngineRpm, 2);
        Assert.Equal(100.0, packet.BrakePercent, 3);
    }

    [Fact]
    public void ParsesInactiveSample()
    {
        var packet = ParseFh6(InactiveHex);

        Assert.False(packet.IsRaceActive);
        Assert.Equal(0, packet.Speed);
        Assert.Equal(0, packet.Gear);
        Assert.Equal(0, packet.CurrentEngineRpm);
        Assert.Equal(0, packet.CarOrdinal);
    }

    [Fact]
    public void ParsesShiftingGear()
    {
        var packet = ParseFh6(ShiftingHex);

        Assert.Equal(11, packet.Gear);
        Assert.True(packet.IsShifting);
        Assert.Equal(255, packet.Throttle);
        Assert.Equal(35.07, packet.Speed, 2);
        Assert.Equal(1, packet.Steer);
        Assert.Equal(1 / 127f, packet.SteerNormalized, 4);
    }

    [Fact]
    public void Fh5ParserUsesFh5Offsets()
    {
        var data = BuildFh5Packet();

        Assert.True(TelemetryParsers.FH5.TryParse(data, out var packet, out var error));
        Assert.Null(error);
        Assert.Equal(GameTitle.FH5, packet.Game);
        Assert.Equal(TelemetryPacketStatus.Complete, packet.Status);

        Assert.Equal(50, packet.Speed, 2);
        Assert.Equal(1234, packet.CarOrdinal);
        Assert.Equal(1, packet.PositionX, 2);
        Assert.Equal(212, packet.TireTempFrontLeft, 2);
        Assert.Equal(5, packet.LapNumber);
        Assert.Equal(-10, packet.Steer);
        Assert.Equal(0, packet.CarGroup); // FH5 无此字段
    }

    [Fact]
    public void Fh6ParserDoesNotShareFh5Offsets()
    {
        var data = BuildFh5Packet();

        Assert.True(TelemetryParsers.FH6.TryParse(data, out var packet, out _));
        Assert.Equal(GameTitle.FH6, packet.Game);

        // FH6 在 256 读速度，而 FH5 的 256 是胎温 212；若共用偏移会得到错误值
        Assert.Equal(212, packet.Speed, 2);
        Assert.NotEqual(50, packet.Speed, 2);
    }

    [Fact]
    public void RejectsShortDatagram()
    {
        var bytes = Convert.FromHexString(HighSpeedHex)[..323];
        Assert.False(TelemetryParsers.FH6.TryParse(bytes, out var packet, out var error));
        Assert.Equal(default, packet);
        Assert.Contains("小于", error);
    }

    [Fact]
    public void LongerDatagramIsParsedButMarkedIncomplete()
    {
        var bytes = new byte[FH6TelemetryOffsets.PacketSize + 8];
        Convert.FromHexString(HighSpeedHex).CopyTo(bytes, 0);

        Assert.True(TelemetryParsers.FH6.TryParse(bytes, out var packet, out var error));
        Assert.Null(error);
        Assert.Equal(4156, packet.CarOrdinal);
        Assert.Equal(TelemetryPacketStatus.Incomplete, packet.Status);
        Assert.False(packet.IsComplete);
        Assert.Contains("预期", packet.ParseWarning);
    }

    [Fact]
    public void FactoryRejectsUnsupportedGames()
    {
        Assert.True(TelemetryParsers.TryGet(GameTitle.FH5, out var fh5));
        Assert.Equal(GameTitle.FH5, fh5.Game);

        Assert.True(TelemetryParsers.TryGet(GameTitle.FH6, out var fh6));
        Assert.Equal(GameTitle.FH6, fh6.Game);

        Assert.False(TelemetryParsers.TryGet(GameTitle.FH4, out _));
        Assert.False(TelemetryParsers.TryGet(GameTitle.Unknown, out _));
        Assert.Null(TelemetryParsers.Get(GameTitle.Unknown));
    }

    [Fact]
    public void NonFiniteFloatFieldsAreSanitized()
    {
        var data = new byte[FH6TelemetryOffsets.PacketSize];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(FH6TelemetryOffsets.IsRaceOn), 1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH6TelemetryOffsets.Speed), float.NaN);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH6TelemetryOffsets.CurrentEngineRpm), float.PositiveInfinity);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH6TelemetryOffsets.EngineMaxRpm), float.NegativeInfinity);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(FH6TelemetryOffsets.PositionX), float.NaN);

        Assert.True(TelemetryParsers.FH6.TryParse(data, out var packet, out _));

        Assert.Equal(0f, packet.Speed);
        Assert.Equal(0f, packet.CurrentEngineRpm);
        Assert.Equal(0f, packet.EngineMaxRpm);
        Assert.Equal(0f, packet.PositionX);
    }

    [Fact]
    public void ConvertsUnits()
    {
        Assert.Equal(100.0, TelemetryPacket.FahrenheitToCelsius(212f), 3);
        Assert.Equal(0.0, TelemetryPacket.FahrenheitToCelsius(32f), 3);

        var packet = ParseFh6(HighSpeedHex);
        Assert.Equal(packet.Throttle / 255f * 100f, packet.ThrottlePercent, 3);
        Assert.Equal(packet.Fuel * 100f, packet.FuelPercent, 3);
    }
}
