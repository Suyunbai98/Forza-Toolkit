using System.Net;
using System.Net.Sockets;

namespace FH6Manager.Core.Telemetry;

/// <summary>监听 Forza Data Out UDP 包，按指定游戏的解析器解析后写入 <see cref="TelemetryHub"/>。</summary>
public sealed class TelemetryListener : IDisposable
{
    private readonly ITelemetryParser _parser;
    private readonly IPAddress _address;
    private readonly int _port;
    private UdpClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public TelemetryListener(int port = 5300)
        : this(TelemetryParsers.FH6, IPAddress.Loopback, port)
    {
    }

    public TelemetryListener(IPAddress address, int port = 5300)
        : this(TelemetryParsers.FH6, address, port)
    {
    }

    public TelemetryListener(ITelemetryParser parser, IPAddress address, int port = 5300)
    {
        _parser = parser;
        _address = address;
        _port = port;
    }

    public TelemetryHub Hub { get; } = new();

    public ITelemetryParser Parser => _parser;

    public int Port => _port;

    public IPAddress Address => _address;

    public bool IsRunning => _loop is { IsCompleted: false };

    public string? LastError { get; private set; }

    /// <summary>最近一次解析失败的说明；收到有效包后清空。</summary>
    public string? LastParseError { get; private set; }

    public void Start()
    {
        if (IsRunning) return;

        var client = new UdpClient(new IPEndPoint(_address, _port))
        {
            Client = { ReceiveBufferSize = 4 * 1024 * 1024 },
        };

        _client = client;
        _cts = new CancellationTokenSource();
        Hub.Reset();
        LastError = null;
        LastParseError = null;

        var token = _cts.Token;
        _loop = Task.Run(() => ReceiveLoopAsync(client, token), token);
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var result = await client.ReceiveAsync(token).ConfigureAwait(false);
                if (_parser.TryParse(result.Buffer, out var packet, out var parseError))
                {
                    LastParseError = null;
                    Hub.Publish(packet);
                }
                else
                {
                    LastParseError = parseError;
                    Hub.PublishInvalid();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (ObjectDisposedException)
        {
            // socket 已关闭
        }
        catch (SocketException ex)
        {
            LastError = ex.Message;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _client?.Close(); } catch { }

        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch { }

        _client?.Dispose();
        _client = null;
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    public void Dispose() => Stop();
}
