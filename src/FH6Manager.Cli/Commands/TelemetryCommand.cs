using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using FH6Manager.Core.Save;
using FH6Manager.Core.Telemetry;

namespace FH6Manager.Cli.Commands;

internal static class TelemetryCommand
{
    public static int Run(string[] args)
    {
        var port = 5300;
        var seconds = 6.0;
        var game = GameTitle.FH6;
        var gameText = "fh6";

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length:
                    int.TryParse(args[++i], out port);
                    break;
                case "--seconds" when i + 1 < args.Length:
                    double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds);
                    break;
                case "--game" when i + 1 < args.Length:
                    gameText = args[++i];
                    game = gameText.Equals("fh5", StringComparison.OrdinalIgnoreCase) ? GameTitle.FH5
                        : gameText.Equals("fh6", StringComparison.OrdinalIgnoreCase) ? GameTitle.FH6
                        : GameTitle.Unknown;
                    break;
            }
        }

        if (port <= 0 || port > 65535)
        {
            Console.Error.WriteLine("端口无效: " + port);
            return 2;
        }

        if (!double.IsFinite(seconds) || seconds <= 0)
        {
            Console.Error.WriteLine("监听秒数必须为有限正数: " + seconds);
            return 2;
        }

        if (!TelemetryParsers.TryGet(game, out var parser))
        {
            Console.Error.WriteLine($"不支持的游戏: {gameText}（可选 fh5 / fh6）");
            return 2;
        }

        UdpClient udp;
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
        }
        catch (SocketException ex)
        {
            Console.Error.WriteLine($"绑定 UDP {port} 失败: {ex.Message}（端口被占用？）");
            return 1;
        }

        using (udp)
        {
            udp.Client.ReceiveTimeout = 1000;

            Console.WriteLine($"监听 0.0.0.0:{port}，{parser.Game.DisplayName()} 遥测，{seconds:0.#} 秒（进入游戏驾驶以产生数据）");

            var clock = Stopwatch.StartNew();
            var lengths = new HashSet<int>();
            var received = 0;
            var invalid = 0;
            var hasPacket = false;
            var hasActive = false;
            var last = default(TelemetryPacket);
            var lastActive = default(TelemetryPacket);
            var activeCount = 0;
            string? firstError = null;
            var nextReport = 1.0;

            while (clock.Elapsed.TotalSeconds < seconds)
            {
                try
                {
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    var data = udp.Receive(ref remote);
                    received++;
                    lengths.Add(data.Length);

                    if (parser.TryParse(data, out var packet, out var parseError))
                    {
                        last = packet;
                        hasPacket = true;

                        if (packet.IsRaceActive)
                        {
                            lastActive = packet;
                            hasActive = true;
                            activeCount++;
                        }
                    }
                    else
                    {
                        invalid++;
                        firstError ??= parseError;
                    }
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
                {
                    // 超时，继续等
                }
                catch (SocketException ex)
                {
                    Console.Error.WriteLine($"接收 UDP 异常: {ex.Message} ({ex.SocketErrorCode})");
                    return 1;
                }

                if (clock.Elapsed.TotalSeconds >= nextReport)
                {
                    nextReport += 1;
                    PrintLine(clock.Elapsed.TotalSeconds, received, hasActive || hasPacket, hasActive ? lastActive : last);
                }
            }

            var elapsed = Math.Max(0.001, clock.Elapsed.TotalSeconds);
            Console.WriteLine();
            Console.WriteLine($"汇总（{parser.Game.DisplayName()}）：{received} 包，有效 {received - invalid}，无效 {invalid}，" +
                              $"其中比赛中 {activeCount} 包，平均 {received / elapsed:0.0} Hz，" +
                              $"包长 [{string.Join(", ", lengths.OrderBy(x => x))}]" +
                              (firstError is null ? "" : $"；首个错误：{firstError}"));

            if (hasActive)
            {
                PrintPacket("最后一帧（比赛中）", lastActive);
            }
            else if (hasPacket)
            {
                PrintPacket("最后一帧（未比赛）", last);
            }
            else
            {
                Console.WriteLine("没有收到有效遥测包。检查：游戏内 Data Out 是否开启、IP/端口是否为本机、是否在驾驶中。");
            }

            return hasPacket ? 0 : 1;
        }
    }

    private static void PrintLine(double seconds, int received, bool hasData, in TelemetryPacket packet)
    {
        if (!hasData)
        {
            Console.WriteLine($"[{seconds,4:0.0}s] 包 {received,6}  （尚未收到有效包）");
            return;
        }

        Console.WriteLine($"[{seconds,4:0.0}s] 包 {received,6}  " +
                          $"{packet.SpeedKmh,6:0.0} km/h  挡位 {GearText(packet)}  " +
                          $"RPM {packet.CurrentEngineRpm,5:0}  油门 {packet.ThrottlePercent,3:0}%  " +
                          $"刹车 {packet.BrakePercent,3:0}%  {(packet.IsRaceActive ? "比赛中" : "未比赛")}");
    }

    private static void PrintPacket(string title, in TelemetryPacket packet)
    {
        Console.WriteLine(title + "：");
        Console.WriteLine($"  游戏 {packet.Game.DisplayName()}  数据包 {(packet.IsComplete ? "完整" : "不完整：" + packet.ParseWarning)}");
        Console.WriteLine($"  速度 {packet.Speed:0.000} m/s = {packet.SpeedKmh:0.0} km/h");
        Console.WriteLine($"  RPM {packet.CurrentEngineRpm:0} / 最大 {packet.EngineMaxRpm:0}");
        Console.WriteLine($"  挡位 {GearText(packet)}  油门 {packet.ThrottlePercent:0}%  刹车 {packet.BrakePercent:0}%  " +
                          $"转向 {packet.Steer}  手刹 {packet.Handbrake}");
        Console.WriteLine($"  位置 X {packet.PositionX:0.0}  Y {packet.PositionY:0.0}  Z {packet.PositionZ:0.0}");
        Console.WriteLine($"  车号 {packet.CarOrdinal}  PI {packet.CarPerformanceIndex}  " +
                          $"驱动 {packet.DrivetrainType}  缸数 {packet.NumCylinders}");
        Console.WriteLine($"  圈数 {packet.LapNumber}  名次 {packet.RacePosition}  比赛时间 {packet.RaceTime:0.00}s");
        Console.WriteLine($"  温度 {packet.TireTempFrontLeft:0.0}/{packet.TireTempFrontRight:0.0}/" +
                          $"{packet.TireTempRearLeft:0.0}/{packet.TireTempRearRight:0.0} °F  " +
                          $"油量 {packet.FuelPercent:0}%  增压 {packet.Boost:0.0} psi");
    }

    private static string GearText(in TelemetryPacket packet) => packet.Gear switch
    {
        0 => packet.IsRaceActive ? "R" : "N",
        11 => "S",
        _ => packet.Gear.ToString(CultureInfo.InvariantCulture),
    };
}
