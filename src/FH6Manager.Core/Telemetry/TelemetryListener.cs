using System.Net;
using System.Net.Sockets;

namespace FH6Manager.Core.Telemetry;

/// <summary>监听 Forza Data Out UDP 包，按指定游戏的解析器解析后写入 <see cref="TelemetryHub"/>。</summary>
public sealed class TelemetryListener : IDisposable
{
    private readonly ITelemetryParser _parser;
    private readonly IPAddress _address;
    private readonly int _port;
    private readonly object _gate = new();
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

    public int ActualPort { get; private set; }

    public IPAddress Address => _address;

    public bool IsRunning
    {
        get
        {
            lock (_gate) return _loop is { IsCompleted: false };
        }
    }

    public string? LastError { get; private set; }

    /// <summary>接收循环因 SocketException 等异常退出时触发，携带错误说明。</summary>
    public event Action<string>? ListenFailed;

    /// <summary>最近一次解析失败的说明；收到有效包后清空。</summary>
    public string? LastParseError { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is { IsCompleted: false }) return;

            UdpClient? client = null;
            try
            {
                client = new UdpClient(new IPEndPoint(_address, _port));
                client.Client.ReceiveBufferSize = 4 * 1024 * 1024;
                ActualPort = ((IPEndPoint)client.Client.LocalEndPoint!).Port;
            }
            catch
            {
                try { client?.Dispose(); } catch { /* 忽略 */ }
                throw;
            }

            _client = client;
            _cts = new CancellationTokenSource();
            Hub.Reset();
            LastError = null;
            LastParseError = null;

            var token = _cts.Token;
            _loop = Task.Run(() => ReceiveLoopAsync(client, token), token);
        }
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
        catch (SocketException ex) when (!token.IsCancellationRequested)
        {
            LastError = ex.Message;
            ListenFailed?.Invoke(ex.Message);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            LastError = ex.Message;
            ListenFailed?.Invoke(ex.Message);
        }
        catch (Exception)
        {
            // 主动 Stop() 取消 ReceiveAsync 时 Winsock 可能抛 WSA_OPERATION_ABORTED/WSAEINTR；
            // 属于正常关闭，不向外部误报监听故障。
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cts;
        UdpClient? client;
        Task? loop;
        lock (_gate)
        {
            cts = _cts;
            client = _client;
            loop = _loop;
            _cts = null;
            _client = null;
            _loop = null;
            ActualPort = 0;
        }

        try { cts?.Cancel(); } catch { }
        try { client?.Close(); } catch { }
        try { client?.Dispose(); } catch { }

        // 取消 + 关闭 socket 后接收循环会立即退出；这里不在调用线程（尤其 UI 线程）同步 Wait(2s)。
        if (loop is not null)
        {
            _ = loop.ContinueWith(_ =>
            {
                try { cts?.Dispose(); } catch { /* 忽略 */ }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        else
        {
            try { cts?.Dispose(); } catch { /* 忽略 */ }
        }
    }

    public void Dispose() => Stop();
}
