using System.Diagnostics;

namespace FH6Manager.Core.Telemetry;

/// <summary>保存最新遥测包与收包统计，供 UI 线程轮询。</summary>
public sealed class TelemetryHub
{
    private readonly object _gate = new();
    private ForzaTelemetryPacket _latest;
    private long _lastTimestamp;
    private long _packets;
    private long _invalidPackets;

    public long Packets
    {
        get { lock (_gate) return _packets; }
    }

    public long InvalidPackets
    {
        get { lock (_gate) return _invalidPackets; }
    }

    internal void Publish(in ForzaTelemetryPacket packet)
    {
        lock (_gate)
        {
            _latest = packet;
            _lastTimestamp = Stopwatch.GetTimestamp();
            _packets++;
        }
    }

    internal void PublishInvalid()
    {
        lock (_gate)
        {
            _invalidPackets++;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _latest = default;
            _lastTimestamp = 0;
            _packets = 0;
            _invalidPackets = 0;
        }
    }

    /// <summary>取最新一包；没有数据时返回 false。</summary>
    public bool TryGetSnapshot(out ForzaTelemetryPacket packet, out TimeSpan age)
    {
        lock (_gate)
        {
            if (_lastTimestamp == 0)
            {
                packet = default;
                age = TimeSpan.MaxValue;
                return false;
            }

            packet = _latest;
            age = Stopwatch.GetElapsedTime(_lastTimestamp);
            return true;
        }
    }
}
