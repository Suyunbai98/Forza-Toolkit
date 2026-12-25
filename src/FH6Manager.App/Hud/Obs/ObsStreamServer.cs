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

    private const int MaxHeaderBytes = 4096;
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
let busy = false;
function connect() {
  const ws = new WebSocket(`ws://${location.host}/ws/${ch}`);
  ws.binaryType = 'blob';
  ws.onmessage = async (e) => {
    if (busy) return;
    busy = true;
    try {
      const bmp = await createImageBitmap(e.data);
      if (canvas.width !== bmp.width || canvas.height !== bmp.height) {
        canvas.width = bmp.width;
        canvas.height = bmp.height;
      }
      ctx.clearRect(0, 0, canvas.width, canvas.height);
      ctx.drawImage(bmp, 0, 0);
      bmp.close();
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

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, WebSocket>> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;

    public int Port { get; private set; }

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };

    public int TotalConnections
    {
        get
        {
            var total = 0;
            foreach (var channel in _clients.Values) total += channel.Count;
            return total;
        }
    }

    /// <summary>O(1) 判空；渲染线程每个 Tick 最多调用 4 次，不枚举客户端。</summary>
    public bool HasSubscribers(string channel) =>
        _clients.TryGetValue(channel, out var set) && !set.IsEmpty;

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

        foreach (var channel in _clients.Values)
        {
            foreach (var pair in channel)
            {
                try { pair.Value.Abort(); } catch { /* 忽略 */ }
                try { pair.Value.Dispose(); } catch { /* 忽略 */ }
            }
        }
        _clients.Clear();

        try { acceptTask?.Wait(500); } catch { /* 退出时忽略超时 */ }
        try { cts?.Dispose(); } catch { /* 忽略 */ }
    }

    public void Dispose() => Stop();

    /// <summary>向指定频道的在线客户端并发广播一帧 WebP；失败/关闭的客户端自动移除并释放。</summary>
    public async Task BroadcastAsync(string channel, ReadOnlyMemory<byte> webpBytes, CancellationToken cancellationToken = default)
    {
        if (!_clients.TryGetValue(channel, out var set) || set.IsEmpty || webpBytes.IsEmpty)
            return;

        var tasks = new List<Task>(set.Count);
        foreach (var pair in set)
            tasks.Add(SendOneAsync(channel, set, pair.Key, pair.Value, webpBytes, cancellationToken));

        try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* 单客户端失败已在内部处理 */ }
    }

    private async Task SendOneAsync(string channel, ConcurrentDictionary<Guid, WebSocket> set, Guid id, WebSocket socket,
        ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        try
        {
            if (socket.State != WebSocketState.Open)
            {
                RemoveClient(set, id, socket);
                return;
            }

            await socket.SendAsync(payload, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            RemoveClient(set, id, socket);
        }
    }

    private static void RemoveClient(ConcurrentDictionary<Guid, WebSocket> set, Guid id, WebSocket socket)
    {
        if (!set.TryRemove(id, out var removed)) return;
        try { removed.Abort(); } catch { /* 忽略 */ }
        try { removed.Dispose(); } catch { /* 忽略 */ }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            catch (Exception)
            {
                if (token.IsCancellationRequested) break;
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, token), CancellationToken.None);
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

                var (method, path, headers) = request.Value;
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
                        headers.TryGetValue("Sec-WebSocket-Key", out var key) &&
                        !string.IsNullOrWhiteSpace(key))
                    {
                        await HandleWebSocketAsync(stream, channel.ToLowerInvariant(), key.Trim(), token).ConfigureAwait(false);
                        return;
                    }
                }
                else if (Channels.Contains(path[1..], StringComparer.OrdinalIgnoreCase) && path.StartsWith('/'))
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

    private async Task HandleWebSocketAsync(NetworkStream stream, string channel, string key, CancellationToken token)
    {
        var accept = Convert.ToBase64String(
            SHA1.HashData(Encoding.UTF8.GetBytes(key + WebSocketGuid)));
        var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                       $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);

        using var socket = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null,
            keepAliveInterval: TimeSpan.FromSeconds(15));
        var id = Guid.NewGuid();
        var set = _clients.GetOrAdd(channel, _ => new ConcurrentDictionary<Guid, WebSocket>());
        set[id] = socket;

        try
        {
            var buffer = new byte[256];
            while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch (Exception) { /* 忽略关闭握手失败 */ }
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
            set.TryRemove(id, out _);
            try { if (socket.State != WebSocketState.Closed) socket.Abort(); } catch { /* 忽略 */ }
        }
    }

    private static async Task<(string Method, string Path, Dictionary<string, string> Headers)?> ReadRequestAsync(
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

            return (requestLine[0], path, headers);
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
