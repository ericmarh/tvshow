using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace TvShow.Sender;

public sealed class SenderServer : IAsyncDisposable
{
    public const int DefaultControlPort = 47800;
    public const int DefaultMediaPort = 47801;
    public const int DefaultHttpPort = 47890;
    /// <summary>Fixed rendezvous port receivers broadcast discovery requests to.</summary>
    public const int DiscoveryPort = 47801;
    public const int MaxConcurrentSessions = 4;

    private readonly Func<SessionSettings> _settingsProvider;
    private readonly string _ffmpegPath;
    private readonly string _apkPath;
    private readonly string _gpuNames;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private TcpListener? _control;
    private TcpListener? _media;
    private TcpListener? _http;
    private UdpClient? _udp;
    private Task[] _loops = Array.Empty<Task>();
    private readonly Dictionary<string, StreamingSession> _sessions = new(StringComparer.Ordinal);
    private bool _running;
    private int _controlPort = DefaultControlPort;
    private int _mediaPort = DefaultMediaPort;
    private int _httpPort = DefaultHttpPort;

    public int ControlPort => _controlPort;
    public int MediaPort => _mediaPort;
    public int HttpPort => _httpPort;

    /// <summary>Sets the three service ports used by the next StartAsync. Discovery stays UDP 47801.</summary>
    public void ConfigurePorts(int controlPort, int mediaPort, int httpPort)
    {
        if (controlPort < 1 || controlPort > 65535 ||
            mediaPort < 1 || mediaPort > 65535 ||
            httpPort < 1 || httpPort > 65535)
            throw new ArgumentOutOfRangeException(nameof(controlPort), "端口必须在 1–65535 之间");
        if (controlPort == mediaPort || controlPort == httpPort || mediaPort == httpPort)
            throw new ArgumentException("控制、媒体、HTTPS 端口不能相同");
        lock (_gate)
        {
            if (_running) throw new InvalidOperationException("请先停止共享，再修改端口");
            _controlPort = controlPort;
            _mediaPort = mediaPort;
            _httpPort = httpPort;
        }
    }

    public bool IsRunning
    {
        get { lock (_gate) return _running; }
    }

    public string InstallUrl => $"https://{NetworkUtil.GetPrimaryIPv4()}:{_httpPort}/tvshow-receiver.apk";
    public string InstallPageUrl => $"https://{NetworkUtil.GetPrimaryIPv4()}:{_httpPort}/";
    public string ApkPath => _apkPath;
    public string FfmpegPath => _ffmpegPath;
    public string GpuNames => _gpuNames;

    public event Action<string>? Log;
    public event Action<SessionInfo>? SessionPending;
    public event Action<SessionInfo>? StreamingStarted;
    public event Action<SessionInfo, string>? SessionEnded;
    public event Action<ReceiverStats>? StatsReceived;

    public SenderServer(Func<SessionSettings> settingsProvider, string ffmpegPath,
        string apkPath, string gpuNames)
    {
        _settingsProvider = settingsProvider;
        _ffmpegPath = ffmpegPath;
        _apkPath = apkPath;
        _gpuNames = gpuNames;
    }

    public async Task StartAsync()
    {
        lock (_gate)
        {
            if (_running) return;
            _cts = new CancellationTokenSource();
        }
        CancellationToken token = _cts!.Token;
        try
        {
            var control = new TcpListener(IPAddress.Any, _controlPort);
            StartTcp(control, "控制", _controlPort);
            _control = control;
            var media = new TcpListener(IPAddress.Any, _mediaPort);
            StartTcp(media, "媒体", _mediaPort);
            _media = media;
            var http = new TcpListener(IPAddress.Any, _httpPort);
            StartTcp(http, "APK 下载", _httpPort);
            _http = http;

            var udp = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                udp.EnableBroadcast = true;
            }
            catch (SocketException ex)
            {
                udp.Dispose();
                throw new IOException($"UDP 端口 {DiscoveryPort} 已被占用或无法监听：{ex.Message}", ex);
            }
            _udp = udp;

            lock (_gate) _running = true;
            _loops = new[]
            {
                ControlAcceptLoopAsync(token),
                MediaAcceptLoopAsync(token),
                HttpAcceptLoopAsync(token),
                DiscoveryLoopAsync(token)
            };
            Log?.Invoke($"共享服务已启动 · TLS 控制 TCP {_controlPort} / TLS 媒体 TCP {_mediaPort} / AES-GCM 发现 UDP {DiscoveryPort} / TLS HTTPS APK {_httpPort}");
            Log?.Invoke($"电视端安装地址：{InstallPageUrl}");
        }
        catch
        {
            CloseListeners();
            _cts?.Dispose();
            _cts = null;
            throw;
        }
    }

    private static void StartTcp(TcpListener listener, string label, int port)
    {
        try
        {
            listener.Start(64);
        }
        catch (SocketException ex)
        {
            throw new IOException($"{label}端口 {port} 已被占用或无法监听：{ex.Message}", ex);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        StreamingSession[] sessions;
        Task[] loops;
        lock (_gate)
        {
            if (!_running && _cts == null) return;
            _running = false;
            cts = _cts;
            _cts = null;
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
            loops = _loops;
            _loops = Array.Empty<Task>();
        }
        try
        {
            cts?.Cancel();
        }
        catch
        {
        }
        foreach (StreamingSession session in sessions) session.Abort("共享已停止");
        CloseListeners();
        if (loops.Length > 0)
        {
            try
            {
                await Task.WhenAny(Task.WhenAll(loops), Task.Delay(1800));
            }
            catch
            {
            }
        }
        if (sessions.Length > 0)
        {
            try
            {
                await Task.WhenAny(Task.WhenAll(sessions.Select(s => s.Completion)), Task.Delay(1800));
            }
            catch
            {
            }
        }
        cts?.Dispose();
    }

    private void CloseListeners()
    {
        try { _control?.Stop(); } catch { }
        try { _media?.Stop(); } catch { }
        try { _http?.Stop(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _control = null;
        _media = null;
        _http = null;
        _udp = null;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task ControlAcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _control!.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested) break;
                Log?.Invoke("控制端口接受连接异常：" + ex.Message);
                await Task.Delay(80, token);
                continue;
            }
            _ = Task.Run(() => HandleControlClientAsync(client, token));
        }
    }

    private async Task HandleControlClientAsync(TcpClient client, CancellationToken serverToken)
    {
        StreamingSession? session = null;
        string? endedMessage = null;
        try
        {
            client.NoDelay = true;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            Stream stream = await TlsTransport.AcceptAsync(client, serverToken);
            var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
            var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true)
            {
                NewLine = "\n",
                AutoFlush = false
            };

            string? line;
            using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken))
            {
                readCts.CancelAfter(6000);
                line = await reader.ReadLineAsync(readCts.Token);
            }
            long helloReceivedUs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;
            if (string.IsNullOrWhiteSpace(line)) return;

            JsonObject? hello;
            try
            {
                hello = JsonNode.Parse(line) as JsonObject;
            }
            catch
            {
                await WriteLineAsync(writer, ErrorJson("握手消息不是有效 JSON"));
                return;
            }
            if (hello == null || (hello["type"]?.GetValue<string>() ?? "") != "hello")
            {
                await WriteLineAsync(writer, ErrorJson("握手消息类型无效"));
                return;
            }

            string device = (hello["device"]?.GetValue<string>() ?? "Android TV").Trim();
            if (device.Length > 80) device = device[..80];
            var receiver = new ReceiverHello(
                device,
                GetBool(hello, "hevc"),
                GetBool(hello, "h264_4k"),
                GetBool(hello, "hevc1080"),
                GetBool(hello, "h264"),
                (int)GetLong(hello, "displayWidth"),
                (int)GetLong(hello, "displayHeight"));

            bool busy = false;
            string? planError = null;
            lock (_gate)
            {
                if (_sessions.Count >= MaxConcurrentSessions) busy = true;
                else
                {
                    try
                    {
                        SessionSettings settings = _settingsProvider();
                        StreamPlan plan = StreamPlanner.BuildPlan(settings, receiver, _gpuNames);
                        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
                        session = new StreamingSession(client, reader, writer, token, plan, settings,
                            receiver, helloReceivedUs, _mediaPort, _httpPort, _ffmpegPath,
                            msg => Log?.Invoke(msg),
                            info => StreamingStarted?.Invoke(info),
                            stats => StatsReceived?.Invoke(stats),
                            msg => endedMessage = msg);
                        session.Completion = session.RunAsync(serverToken);
                        _sessions[token] = session;
                    }
                    catch (Exception ex)
                    {
                        planError = ex.Message;
                    }
                }
            }

            if (busy)
            {
                Log?.Invoke($"拒绝 {device}：已达到同时投屏上限（{MaxConcurrentSessions} 台）");
                await WriteLineAsync(writer, ErrorJson($"已达到同时投屏设备上限（{MaxConcurrentSessions} 台），请先断开一台电视"));
                return;
            }
            if (session == null || planError != null)
            {
                Log?.Invoke($"无法为 {device} 创建会话：{planError ?? "未知错误"}");
                await WriteLineAsync(writer, ErrorJson(planError ?? "无法创建投屏会话"));
                return;
            }

            Log?.Invoke($"电视端 {device} 正在连接（{session.Info.Width}×{session.Info.Height}@{session.Info.Fps} {session.Info.CodecLabel}，独立编码会话）");
            SessionPending?.Invoke(session.Info);
            try
            {
                await session.Completion;
            }
            catch (Exception ex)
            {
                Log?.Invoke("会话任务异常：" + ex.Message);
            }
            if (!serverToken.IsCancellationRequested)
                SessionEnded?.Invoke(session.Info, endedMessage ?? "投屏已结束");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!serverToken.IsCancellationRequested)
                Log?.Invoke("控制连接异常：" + ex.Message);
        }
        finally
        {
            if (session != null)
            {
                lock (_gate)
                {
                    _sessions.Remove(session.Token);
                }
            }
            try { client.Close(); } catch { }
        }
    }

    private async Task MediaAcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _media!.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested) break;
                Log?.Invoke("媒体端口接受连接异常：" + ex.Message);
                await Task.Delay(80, token);
                continue;
            }
            _ = Task.Run(() => HandleMediaClientAsync(client, token));
        }
    }

    private async Task HandleMediaClientAsync(TcpClient client, CancellationToken serverToken)
    {
        bool attached = false;
        try
        {
            client.NoDelay = true;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            Stream stream = await TlsTransport.AcceptAsync(client, serverToken);
            string? line = await ReadAsciiLineAsync(stream, 256, 5000, serverToken);
            if (line == null || !line.StartsWith("TVSHOW_MEDIA ", StringComparison.Ordinal))
            {
                await WriteAsciiAsync(stream, "TVSHOW_FAIL\n", serverToken);
                return;
            }
            string token = line["TVSHOW_MEDIA ".Length..].Trim();
            StreamingSession? session;
            lock (_gate) _sessions.TryGetValue(token, out session);
            if (session == null || !session.AttachMedia(client, stream))
            {
                await WriteAsciiAsync(stream, "TVSHOW_FAIL\n", serverToken);
                return;
            }
            attached = true; // ownership passes to StreamingSession
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (!serverToken.IsCancellationRequested)
                Log?.Invoke("媒体握手异常：" + ex.Message);
        }
        finally
        {
            if (!attached)
            {
                try { client.Close(); } catch { }
            }
        }
    }

    private async Task DiscoveryLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult received = await _udp!.ReceiveAsync(token);
                if (!DiscoveryCrypto.TryDecrypt(received.Buffer, 0, received.Buffer.Length, out string plaintext))
                    continue;
                JsonObject? request;
                try
                {
                    request = JsonNode.Parse(plaintext) as JsonObject;
                }
                catch
                {
                    continue;
                }
                if (request == null || (request["type"]?.GetValue<string>() ?? "") != "discover")
                    continue;
                long version = 0;
                try { version = request["v"]?.GetValue<long>() ?? 0; } catch { }
                if (version != 1) continue;
                string requestNonce = request["nonce"]?.GetValue<string>() ?? "";
                if (requestNonce.Length < 8 || requestNonce.Length > 64) continue;
                string host = NetworkUtil.GetLocalIPv4For(received.RemoteEndPoint.Address);
                var json = new JsonObject
                {
                    ["magic"] = "TVSHOW1",
                    ["name"] = Environment.MachineName,
                    ["host"] = host,
                    ["port"] = _controlPort,
                    ["version"] = "1.0.0",
                    ["nonce"] = requestNonce
                };
                byte[] bytes = DiscoveryCrypto.Encrypt(Encoding.UTF8.GetBytes(json.ToJsonString()));
                try
                {
                    await _udp.SendAsync(bytes, received.RemoteEndPoint, token);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                    if (!token.IsCancellationRequested) Log?.Invoke("发现回复发送失败：" + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) Log?.Invoke("局域网发现服务异常：" + ex.Message);
        }
    }

    private async Task HttpAcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _http!.AcceptTcpClientAsync(token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                if (token.IsCancellationRequested) break;
                await Task.Delay(80, token);
                continue;
            }
            _ = Task.Run(() => HandleHttpClientAsync(client, token));
        }
    }

    private async Task HandleHttpClientAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(8000);
            CancellationToken ct = timeoutCts.Token;
            Stream stream = await TlsTransport.AcceptAsync(client, ct);
            string? request = await ReadHttpHeadersAsync(stream, 8192, ct);
            if (request == null) return;
            string firstLine = request.Split("\r\n")[0];
            string[] parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return;
            string method = parts[0].ToUpperInvariant();
            string path = parts[1].Split('?')[0];
            bool head = method == "HEAD";
            if (method != "GET" && !head)
            {
                await SendTextAsync(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8", "仅支持 GET / HEAD", false, ct);
                return;
            }
            if (path == "/version.json")
            {
                string? dir = Path.GetDirectoryName(_apkPath);
                string metaPath = Path.Combine(dir ?? "", "receiver-version.json");
                if (!File.Exists(metaPath))
                {
                    await SendTextAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                        "receiver-version.json 尚未生成", head, ct);
                    return;
                }
                string body = await File.ReadAllTextAsync(metaPath, ct);
                await SendTextAsync(stream, 200, "OK", "application/json; charset=utf-8", body, head, ct);
                return;
            }
            if (path == "/tvshow-receiver.apk")
            {
                if (!File.Exists(_apkPath))
                {
                    await SendTextAsync(stream, 404, "Not Found", "text/plain; charset=utf-8",
                        "接收端 APK 尚未放入电脑端程序目录。", head, ct);
                    return;
                }
                var info = new FileInfo(_apkPath);
                string header = "HTTP/1.1 200 OK\r\n" +
                                "Content-Type: application/vnd.android.package-archive\r\n" +
                                $"Content-Length: {info.Length}\r\n" +
                                "Content-Disposition: attachment; filename=\"tvshow-receiver.apk\"\r\n" +
                                "Cache-Control: no-store\r\n" +
                                "Connection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(header), ct);
                if (!head)
                {
                    await using var fs = new FileStream(_apkPath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await fs.CopyToAsync(stream, ct);
                }
                await stream.FlushAsync(ct);
                return;
            }
            if (path == "/" || path == "/index.html")
            {
                string url = InstallUrl;
                string html = "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">" +
                              "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                              "<title>TVShow · 接收端安装</title><style>" +
                              "body{margin:0;min-height:100vh;display:grid;place-items:center;background:#07101d;color:#eff7ff;font-family:system-ui,'Microsoft YaHei',sans-serif}" +
                              ".card{width:min(620px,88vw);padding:44px;border:1px solid #25405a;border-radius:24px;background:linear-gradient(145deg,#12243a,#0a1424);box-shadow:0 28px 80px #0008}" +
                              "h1{margin:0 0 10px;font-size:38px}p{color:#9cb2ce;line-height:1.7;font-size:17px}" +
                              "a.btn{display:inline-block;margin-top:18px;padding:16px 26px;border-radius:14px;background:#2be0c4;color:#05201c;text-decoration:none;font-weight:700;font-size:19px}" +
                              "code{display:block;margin-top:20px;padding:12px 16px;border-radius:10px;background:#050c16;color:#80d8ff;word-break:break-all}" +
                              "small{display:block;margin-top:18px;color:#6f87a4}" +
                              "</style></head><body><div class=\"card\"><h1>TVShow 接收端</h1>" +
                              "<p>在安卓电视 / 平板上安装 TVShow 接收端，然后与这台电脑连接同一局域网。支持 4K60 视频与 48 kHz 立体声数字 PCM 音频。</p>" +
                              $"<a class=\"btn\" href=\"/tvshow-receiver.apk\">下载 tvshow-receiver.apk</a>" +
                              $"<code>{url}</code><small>APK 版本 1.0.0 · HTTPS 自签证书（TVShow Local Root CA）· 仅限局域网内分发</small></div></body></html>";
                await SendTextAsync(stream, 200, "OK", "text/html; charset=utf-8", html, head, ct);
                return;
            }
            if (path == "/health")
            {
                await SendTextAsync(stream, 200, "OK", "application/json; charset=utf-8",
                    "{\"ok\":true,\"app\":\"TVShow\",\"version\":\"1.0.0\"}", head, ct);
                return;
            }
            if (path == "/favicon.ico")
            {
                byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header, ct);
                return;
            }
            await SendTextAsync(stream, 404, "Not Found", "text/plain; charset=utf-8", "Not Found", head, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) Log?.Invoke("APK HTTPS 服务异常：" + ex.Message);
        }
        finally
        {
            try { client.Close(); } catch { }
        }
    }

    private static async Task SendTextAsync(Stream stream, int code, string reason,
        string contentType, string body, bool head, CancellationToken token)
    {
        byte[] payload = Encoding.UTF8.GetBytes(body);
        string header = $"HTTP/1.1 {code} {reason}\r\n" +
                        $"Content-Type: {contentType}\r\n" +
                        $"Content-Length: {payload.Length}\r\n" +
                        "Cache-Control: no-store\r\n" +
                        "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), token);
        if (!head) await stream.WriteAsync(payload, token);
        await stream.FlushAsync(token);
    }

    private static async Task<string?> ReadHttpHeadersAsync(Stream stream, int maxBytes, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (ms.Length < maxBytes)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
            if (n <= 0) break;
            ms.Write(buffer, 0, n);
            byte[] current = ms.GetBuffer();
            int len = (int)ms.Length;
            if (len >= 4 && current[len - 4] == '\r' && current[len - 3] == '\n' &&
                current[len - 2] == '\r' && current[len - 1] == '\n')
                return Encoding.ASCII.GetString(current, 0, len);
        }
        return null;
    }

    private static async Task<string?> ReadAsciiLineAsync(Stream stream, int maxLength,
        int timeoutMs, CancellationToken outerToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        cts.CancelAfter(timeoutMs);
        var bytes = new List<byte>(64);
        var one = new byte[1];
        while (bytes.Count < maxLength)
        {
            int n = await stream.ReadAsync(one.AsMemory(0, 1), cts.Token);
            if (n <= 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
            if (one[0] == (byte)'\n') break;
            if (one[0] != (byte)'\r') bytes.Add(one[0]);
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private static async Task WriteAsciiAsync(Stream stream, string text, CancellationToken token)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), token);
        await stream.FlushAsync(token);
    }

    private static JsonObject ErrorJson(string message) =>
        new() { ["type"] = "error", ["message"] = message };

    private static async Task WriteLineAsync(StreamWriter writer, JsonObject json)
    {
        try
        {
            await writer.WriteLineAsync(json.ToJsonString());
            await writer.FlushAsync();
        }
        catch
        {
        }
    }

    private static bool GetBool(JsonObject o, string key)
    {
        try
        {
            JsonNode? node = o[key];
            if (node == null) return false;
            if (node is JsonValue v && v.TryGetValue<bool>(out bool b)) return b;
            if (node is JsonValue v2 && v2.TryGetValue<string>(out string? s)) return s == "true" || s == "1";
        }
        catch
        {
        }
        return false;
    }

    private static long GetLong(JsonObject o, string key)
    {
        try
        {
            JsonNode? node = o[key];
            if (node == null) return 0;
            if (node is JsonValue v && v.TryGetValue<long>(out long n)) return n;
            if (node is JsonValue v2 && v2.TryGetValue<double>(out double d)) return (long)d;
        }
        catch
        {
        }
        return 0;
    }
}
