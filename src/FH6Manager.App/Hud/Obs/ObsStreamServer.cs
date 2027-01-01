using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace FH6Manager.App.Hud.Obs;

/// <summary>
/// 仅回环监听的极简 HTTP / WebSocket 服务：为 4 个 OBS 浏览器源提供内嵌页面与二进制帧通道。
/// 零新增依赖：TcpListener + WebSocket.CreateFromStream；不使用 HttpListener（避开 URL ACL / 管理员权限）。
/// </summary>
public sealed class ObsStreamServer : IDisposable
{
    public static readonly string[] Channels = ["hud", "gforce", "tire", "suspension"];

    private const int MaxHeaderBytes = 16384;
    private const int MaxTotalWebSocketClients = 16;
    private const int MaxConcurrentTcpHandlers = 32;
    internal int SendTimeoutMs { get; set; } = 1000;
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const string PageHtml = """
<!doctype html><html>
<head>
<meta charset="utf-8">
<style>
  html, body { margin: 0; padding: 0; width: 100%; height: 100%; background: transparent; overflow: hidden; }
  canvas { display: block; width: 100%; height: 100%; object-fit: contain; }
</style>
</head>
<body>
<canvas id="c"></canvas>
<script>
const ch = location.pathname.replace(/^\//, '') || 'hud';
const canvas = document.getElementById('c');
const ctx = canvas.getContext('2d', { alpha: true });
ctx.imageSmoothingEnabled = true;
ctx.imageSmoothingQuality = 'high';
let busy = false;
let latestBlob = null;
function connect() {
  const ws = new WebSocket(`ws://${location.host}/ws/${ch}`);
  ws.binaryType = 'blob';
  ws.onmessage = async (e) => {
    latestBlob = e.data;
    if (busy) return;
    busy = true;
    try {
      while (latestBlob !== null) {
        const blob = latestBlob;
        latestBlob = null;
        const bmp = await createImageBitmap(blob);
        if (canvas.width !== bmp.width || canvas.height !== bmp.height) {
          canvas.width = bmp.width;
          canvas.height = bmp.height;
          ctx.imageSmoothingEnabled = true;
          ctx.imageSmoothingQuality = 'high';
        }
        ctx.clearRect(0, 0, canvas.width, canvas.height);
        ctx.drawImage(bmp, 0, 0);
        bmp.close();
      }
    } catch (err) { console.error(err); }
    finally { busy = false; }
  };
  ws.onclose = () => setTimeout(connect, 1500);
  ws.onerror = () => ws.close();
}
connect();
</script>
</body>
</html>
""";

    private sealed class ClientSession
    {
        public required WebSocket Socket { get; init; }
        public SemaphoreSlim SendLock { get; } = new(1, 1);
    }

    private sealed class ChannelState
    {
        public ConcurrentDictionary<Guid, ClientSession> Clients { get; } = new();
        public long Epoch;
    }

    private sealed class PrefixedStream(byte[] prefix, Stream inner) : Stream
    {
        private int _offset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset < prefix.Length)
            {
                var copy = Math.Min(count, prefix.Length - _offset);
                Buffer.BlockCopy(prefix, _offset, buffer, offset, copy);
                _offset += copy;
                return copy;
            }
            return inner.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < prefix.Length)
            {
                var copy = Math.Min(buffer.Length, prefix.Length - _offset);
                prefix.AsMemory(_offset, copy).CopyTo(buffer);
                _offset += copy;
                return ValueTask.FromResult(copy);
            }
            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private readonly ConcurrentDictionary<string, ChannelState> _channels = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _tcpConcurrencyGate = new(MaxConcurrentTcpHandlers, MaxConcurrentTcpHandlers);
    private readonly object _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _activeWebSocketClients;

    public int Port { get; private set; }

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };

    public int TotalConnections
    {
        get
        {
            var total = 0;
            foreach (var state in _channels.Values) total += state.Clients.Count;
            return total;
        }
    }

    /// <summary>O(1) 判空；渲染线程每个 Tick 最多调用 4 次，不枚举客户端。</summary>
    public bool HasSubscribers(string channel) =>
        _channels.TryGetValue(channel, out var state) && !state.Clients.IsEmpty;

    /// <summary>每当该频道接入新订阅端时原子递增，用于触发静止状态下的首帧/清屏补发。</summary>
    public long GetSubscriberEpoch(string channel) =>
        _channels.TryGetValue(channel, out var state) ? Volatile.Read(ref state.Epoch) : 0;

    public void Start(int port)
    {
        lock (_gate)
        {
            if (IsRunning) return;

            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start(32);
            }
            catch
            {
                try { listener.Stop(); } catch { /* 忽略 */ }
                throw;
            }

            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, token));
        }
    }

    public void Stop()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? acceptTask;

        lock (_gate)
        {
            listener = _listener;
            cts = _cts;
            acceptTask = _acceptTask;
            _listener = null;
            _cts = null;
            _acceptTask = null;
        }

        try { cts?.Cancel(); } catch { /* 忽略 */ }
        try { listener?.Stop(); } catch { /* 忽略 */ }

        foreach (var state in _channels.Values)
        {
            foreach (var pair in state.Clients)
            {
                try { pair.Value.Socket.Abort(); } catch { /* 忽略 */ }
                try { pair.Value.Socket.Dispose(); } catch { /* 忽略 */ }
            }
        }
        _channels.Clear();

        try { acceptTask?.Wait(500); } catch { /* 退出时忽略超时 */ }
        try { cts?.Dispose(); } catch { /* 忽略 */ }
    }

    public void Dispose()
    {
        Stop();
        try { _tcpConcurrencyGate.Dispose(); } catch { /* 忽略 */ }
    }

    /// <summary>向指定频道的在线客户端并发广播一帧无损图像；单连接串行写锁保证线程安全，超时/失败客户端自动剔除。</summary>
    public async Task BroadcastAsync(string channel, ReadOnlyMemory<byte> frameBytes, CancellationToken cancellationToken = default)
    {
        if (!_channels.TryGetValue(channel, out var state) || state.Clients.IsEmpty || frameBytes.IsEmpty)
            return;

        var tasks = new List<Task>(state.Clients.Count);
        foreach (var pair in state.Clients)
            tasks.Add(SendOneAsync(state.Clients, pair.Key, pair.Value, frameBytes, cancellationToken));

        try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* 单客户端失败已在内部处理 */ }
    }

    private async Task SendOneAsync(ConcurrentDictionary<Guid, ClientSession> set, Guid id, ClientSession session,
        ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;

        var lockTaken = false;
        try
        {
            var serverToken = _cts?.Token ?? CancellationToken.None;
            using var sendCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken, cancellationToken);
            sendCts.CancelAfter(SendTimeoutMs);

            await session.SendLock.WaitAsync(sendCts.Token).ConfigureAwait(false);
            lockTaken = true;

            if (cancellationToken.IsCancellationRequested) return;
            if (session.Socket.State != WebSocketState.Open)
            {
                RemoveClient(set, id, session);
                return;
            }

            await session.Socket.SendAsync(payload, WebSocketMessageType.Binary, endOfMessage: true, sendCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!lockTaken && cancellationToken.IsCancellationRequested)
        {
            // 等待发送锁时被调用方外部取消，客户端连接本身仍健康，不误剔除
        }
        catch (Exception)
        {
            RemoveClient(set, id, session);
        }
        finally
        {
            if (lockTaken)
                session.SendLock.Release();
        }
    }

    private static void RemoveClient(ConcurrentDictionary<Guid, ClientSession> set, Guid id, ClientSession session)
    {
        if (!set.TryRemove(id, out var removed)) return;
        try { removed.Socket.Abort(); } catch { /* 忽略 */ }
        try { removed.Socket.Dispose(); } catch { /* 忽略 */ }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _tcpConcurrencyGate.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _tcpConcurrencyGate.Release();
                break;
            }
            catch (ObjectDisposedException)
            {
                _tcpConcurrencyGate.Release();
                break;
            }
            catch (SocketException)
            {
                _tcpConcurrencyGate.Release();
                break;
            }
            catch (Exception)
            {
                _tcpConcurrencyGate.Release();
                if (token.IsCancellationRequested) break;
                continue;
            }

            _ = Task.Run(() => HandleClientWithGateAsync(client, token), CancellationToken.None);
        }
    }

    private async Task HandleClientWithGateAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            await HandleClientAsync(client, token).ConfigureAwait(false);
        }
        finally
        {
            _tcpConcurrencyGate.Release();
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var stream = client.GetStream();

                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                headerCts.CancelAfter(TimeSpan.FromSeconds(5));
                var request = await ReadRequestAsync(stream, headerCts.Token).ConfigureAwait(false);
                if (request is null) return;

                var (method, path, headers, leftover) = request.Value;
                if (!method.Equals("GET", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteTextResponseAsync(stream, "405 Method Not Allowed", "text/plain; charset=utf-8",
                        "Method Not Allowed", token).ConfigureAwait(false);
                    return;
                }

                if (path.StartsWith("/ws/", StringComparison.Ordinal))
                {
                    var channel = path[4..];
                    if (Channels.Contains(channel, StringComparer.OrdinalIgnoreCase) &&
                        headers.TryGetValue("Upgrade", out var upgrade) &&
                        upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase) &&
                        headers.TryGetValue("Sec-WebSocket-Key", out var key) &&
                        !string.IsNullOrWhiteSpace(key))
                    {
                        if (headers.TryGetValue("Origin", out var origin) && !IsAllowedOrigin(origin))
                        {
                            await WriteTextResponseAsync(stream, "403 Forbidden", "text/plain; charset=utf-8",
                                "Forbidden Origin", token).ConfigureAwait(false);
                            return;
                        }

                        if (Interlocked.Increment(ref _activeWebSocketClients) > MaxTotalWebSocketClients)
                        {
                            Interlocked.Decrement(ref _activeWebSocketClients);
                            await WriteTextResponseAsync(stream, "503 Service Unavailable", "text/plain; charset=utf-8",
                                "Too Many Connections", token).ConfigureAwait(false);
                            return;
                        }

                        try
                        {
                            Stream wsStream = leftover.Length > 0 ? new PrefixedStream(leftover, stream) : stream;
                            await HandleWebSocketAsync(stream, wsStream, channel.ToLowerInvariant(), key.Trim(), token).ConfigureAwait(false);
                        }
                        finally
                        {
                            Interlocked.Decrement(ref _activeWebSocketClients);
                        }
                        return;
                    }
                }
                else if (path.StartsWith('/') && Channels.Contains(path[1..], StringComparer.OrdinalIgnoreCase))
                {
                    var bytes = Encoding.UTF8.GetBytes(PageHtml);
                    var header = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
                                 $"Content-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token).ConfigureAwait(false);
                    await stream.WriteAsync(bytes, token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                    return;
                }

                await WriteTextResponseAsync(stream, "404 Not Found", "text/plain; charset=utf-8", "Not Found", token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (IOException) { }
        catch (SocketException) { }
        catch (Exception) { /* 单个异常连接不影响服务 */ }
    }

    private bool IsAllowedOrigin(string origin)
    {
        var trimmed = origin.Trim();
        // 既定设计：允许 Origin: null 以兼容部分本地/OBS CEF 环境（本服务仅绑定 127.0.0.1 回环且仅推送只读遥测画面，无状态写操作）。
        if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)) return true;
        return trimmed.Equals($"http://127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals($"http://localhost:{Port}", StringComparison.OrdinalIgnoreCase);
    }

    private async Task HandleWebSocketAsync(NetworkStream rawStream, Stream wsStream, string channel, string key, CancellationToken token)
    {
        var accept = Convert.ToBase64String(
            SHA1.HashData(Encoding.UTF8.GetBytes(key + WebSocketGuid)));
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                       $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await rawStream.WriteAsync(Encoding.ASCII.GetBytes(response), token).ConfigureAwait(false);
        await rawStream.FlushAsync(token).ConfigureAwait(false);

        using var socket = WebSocket.CreateFromStream(wsStream, isServer: true, subProtocol: null,
            keepAliveInterval: TimeSpan.FromSeconds(15));
        var id = Guid.NewGuid();
        var session = new ClientSession { Socket = socket };
        var state = _channels.GetOrAdd(channel, _ => new ChannelState());
        state.Clients[id] = session;
        Interlocked.Increment(ref state.Epoch);

        try
        {
            var buffer = new byte[256];
            while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    state.Clients.TryRemove(id, out _);
                    var lockTaken = false;
                    try
                    {
                        lockTaken = await session.SendLock.WaitAsync(SendTimeoutMs, CancellationToken.None).ConfigureAwait(false);
                        if (lockTaken && socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                        {
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                    }
                    catch (Exception) { /* 忽略关闭握手失败 */ }
                    finally
                    {
                        if (lockTaken) session.SendLock.Release();
                    }
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (ObjectDisposedException) { }
        catch (Exception) { }
        finally
        {
            state.Clients.TryRemove(id, out _);
            try { if (socket.State != WebSocketState.Closed) socket.Abort(); } catch { /* 忽略 */ }
        }
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Headers, byte[] Leftover)?> ReadRequestAsync(
        NetworkStream stream, CancellationToken token)
    {
        var buffer = new byte[1024];
        using var ms = new MemoryStream();

        while (ms.Length <= MaxHeaderBytes)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0) return null;

            ms.Write(buffer, 0, read);
            var data = ms.GetBuffer();
            var length = (int)ms.Length;
            var end = -1;
            for (var i = 3; i < length; i++)
            {
                if (data[i - 3] == '\r' && data[i - 2] == '\n' && data[i - 1] == '\r' && data[i] == '\n')
                {
                    end = i + 1;
                    break;
                }
            }

            if (end < 0) continue;

            var text = Encoding.ASCII.GetString(data, 0, end);
            var lines = text.Split("\r\n", StringSplitOptions.None);
            if (lines.Length == 0) return null;

            var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (requestLine.Length < 2) return null;
            var rawTarget = requestLine[1];
            var query = rawTarget.IndexOf('?');
            var path = query >= 0 ? rawTarget[..query] : rawTarget;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < lines.Length; i++)
            {
                var colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
            }

            var leftoverLen = length - end;
            var leftover = leftoverLen > 0 ? data.AsSpan(end, leftoverLen).ToArray() : [];
            return (requestLine[0], path, headers, leftover);
        }

        return null;
    }

    private static async Task WriteTextResponseAsync(NetworkStream stream, string status, string contentType,
        string body, CancellationToken token)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\n" +
                     "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
}
