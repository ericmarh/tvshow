using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace TvShow.Sender;

/// <summary>
/// One casting session on the sender side: control handshake, media attach,
/// FFmpeg video pipe reader and WASAPI audio feeder.
/// Record layout on the media socket (after the ASCII TVSHOW_OK line):
///   int32 length | byte type | byte flags | int16 reserved | int32 frameId | int64 ptsUs | payload
/// type 1 = Annex-B access unit, type 2 = 48 kHz stereo PCM (20 ms).
/// </summary>
internal sealed class StreamingSession
{
    private const int ControlMagic = 0x54565331;
    private readonly StreamPlan _plan;
    private readonly SessionSettings _settings;
    private readonly ReceiverHello _receiver;
    private readonly long _helloReceivedUs;
    private readonly TcpClient _controlClient;
    private readonly StreamReader _controlReader;
    private readonly StreamWriter _controlWriter;
    private readonly string _ffmpegPath;
    private readonly Action<string> _log;
    private readonly Action<SessionInfo> _started;
    private readonly Action<ReceiverStats> _stats;
    private readonly Action<string> _ended;
    private readonly TaskCompletionSource<(TcpClient Client, Stream Stream)> _mediaTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _fatalTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _controlGate = new(1, 1);
    private readonly object _sendLock = new();
    private CancellationTokenSource? _linkedCts;
    private TcpClient? _mediaClient;
    private Stream? _mediaStream;
    private Process? _ffmpeg;
    private AudioLoopbackFeeder? _audio;
    private Task? _controlReadTask;
    private Task? _ffmpegReadTask;
    private Task? _ffmpegErrTask;
    private volatile bool _abortRequested;
    private volatile string _abortReason = "";
    private volatile bool _endedRaised;
    private readonly StringBuilder _ffmpegTail = new();
    private long _framesSent;
    private long _audioUnitsSent;
    private long _bytesSent;

    public string Token { get; }
    public SessionInfo Info { get; }
    public Task Completion { get; internal set; } = Task.CompletedTask;

    public StreamingSession(TcpClient controlClient, StreamReader reader, StreamWriter writer,
        string token, StreamPlan plan, SessionSettings settings, ReceiverHello receiver,
        long helloReceivedUs, int mediaPort, int httpPort,
        string ffmpegPath, Action<string> log, Action<SessionInfo> started,
        Action<ReceiverStats> stats, Action<string> ended)
    {
        _controlClient = controlClient;
        _controlReader = reader;
        _controlWriter = writer;
        _plan = plan;
        _settings = settings;
        _receiver = receiver;
        _helloReceivedUs = helloReceivedUs;
        _ffmpegPath = ffmpegPath;
        _log = log;
        _started = started;
        _stats = stats;
        _ended = ended;
        Token = token;
        Info = new SessionInfo
        {
            Token = token,
            PcName = plan.PcName,
            Codec = plan.IsHevc ? "hevc" : "h264",
            Width = plan.Width,
            Height = plan.Height,
            Fps = plan.Fps,
            Bitrate = plan.BitrateMbps * 1_000_000,
            Audio = settings.AudioEnabled,
            AudioRate = 48000,
            AudioChannels = 2,
            AudioBits = 16,
            MediaPort = mediaPort,
            HttpPort = httpPort,
            Scaled = plan.Scaled,
            Encoder = plan.Encoder,
            Version = "1.0.0",
            ReceiverDevice = receiver.Device
        };
    }

    public bool AttachMedia(TcpClient client, Stream tlsStream)
    {
        if (_abortRequested) return false;
        return _mediaTcs.TrySetResult((client, tlsStream));
    }

    /// <summary>Stops the session from any thread; RunAsync will still run its cleanup/finally block.</summary>
    public void Abort(string reason)
    {
        if (_abortRequested) return;
        _abortRequested = true;
        _abortReason = reason;
        _fatalTcs.TrySetResult(reason);
        _mediaTcs.TrySetCanceled();
        try
        {
            _linkedCts?.Cancel();
        }
        catch
        {
        }
        try
        {
            _controlClient.Close();
        }
        catch
        {
        }
        try
        {
            _mediaClient?.Close();
        }
        catch
        {
        }
        KillFfmpeg();
    }

    private void Fatal(string message)
    {
        if (_abortRequested) return;
        _fatalTcs.TrySetResult(message);
        // Do not touch sockets from arbitrary threads; RunAsync wakes and performs cleanup.
    }

    public async Task RunAsync(CancellationToken serverToken)
    {
        string endMessage = "投屏已结束";
        bool wasError = false;
        _linkedCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
        using var registration = _linkedCts.Token.Register(() =>
        {
            if (!_abortRequested) Abort("共享已停止");
        });
        try
        {
            var sessionJson = new JsonObject
            {
                ["type"] = "session",
                ["token"] = Token,
                ["pcName"] = Info.PcName,
                ["codec"] = Info.Codec,
                ["width"] = Info.Width,
                ["height"] = Info.Height,
                ["fps"] = Info.Fps,
                ["bitrate"] = Info.Bitrate,
                ["audio"] = Info.Audio,
                ["audioRate"] = Info.AudioRate,
                ["audioChannels"] = Info.AudioChannels,
                ["audioBits"] = Info.AudioBits,
                ["mediaPort"] = Info.MediaPort,
                ["httpPort"] = Info.HttpPort,
                ["scaled"] = Info.Scaled,
                ["encoder"] = Info.Encoder,
                ["version"] = Info.Version,
                ["serverTimeUs"] = EpochUs(),
                ["helloRecvUs"] = _helloReceivedUs,
                ["videoFirst"] = _settings.VideoFirst,
                ["allowInput"] = _settings.AllowInput
            };
            await WriteControlAsync(sessionJson, _linkedCts.Token);
            _controlReadTask = Task.Run(() => ControlReadLoopAsync(_linkedCts.Token));

            Task delay = Task.Delay(15000, _linkedCts.Token);
            Task first = await Task.WhenAny(_mediaTcs.Task, _controlReadTask, delay);
            if (first != _mediaTcs.Task)
            {
                if (_abortRequested)
                {
                    endMessage = _abortReason;
                }
                else
                {
                    wasError = true;
                    endMessage = _controlReadTask.IsCompleted
                        ? "电视端在建立媒体通道前关闭了连接"
                        : "等待电视端打开媒体通道超时";
                }
                return;
            }

            (TcpClient media, Stream attachedStream) = await _mediaTcs.Task;
            media.NoDelay = true;
            _mediaClient = media;
            _mediaStream = attachedStream;
            try
            {
                media.Client.SendBufferSize = 1024 * 1024;
            }
            catch
            {
            }

            byte[] ok = Encoding.ASCII.GetBytes("TVSHOW_OK\n");
            await _mediaStream.WriteAsync(ok, _linkedCts.Token);
            await _mediaStream.FlushAsync(_linkedCts.Token);

            // Start audio capture before FFmpeg. Some WASAPI endpoints take
            // 100-300 ms to open; starting them first ensures audio units for a
            // given PTS are already arriving when the video keyframe is joined.
            if (_settings.AudioEnabled)
            {
                _audio = new AudioLoopbackFeeder(SendAudioRecord, _log, Fatal, _linkedCts.Token,
                    _settings.AudioDeviceId);
                _audio.Start();
                _log("数字音频：48 kHz / 16-bit / 立体声 PCM（系统回环采集）");
            }
            StartEncoder();

            _log($"投屏会话开始：{_receiver.Device} → {Info.Width}×{Info.Height}@{Info.Fps} " +
                 $"{Info.CodecLabel} {_plan.BitrateMbps} Mbps · {_plan.Encoder}");
            if (_settings.AllowInput)
                _log("远程输入：已允许本会话的遥控器 / 鼠标 / 键盘 / 触摸操作控制电脑前台");
            try
            {
                _started(Info);
            }
            catch
            {
            }

            Task<string> endSignal = _fatalTcs.Task;
            Task finished = await Task.WhenAny(_controlReadTask, _ffmpegReadTask!, endSignal);
            if (finished == endSignal)
            {
                if (_abortRequested)
                {
                    endMessage = _abortReason;
                }
                else
                {
                    wasError = true;
                    endMessage = await endSignal;
                }
            }
            else if (finished == _controlReadTask)
            {
                if (!_abortRequested)
                {
                    wasError = true;
                    endMessage = "电视端已断开连接";
                }
                else
                {
                    endMessage = _abortReason;
                }
            }
            else
            {
                // FFmpeg stdout closed: either an explicit abort or an encoder failure.
                await Task.WhenAny(_ffmpegErrTask ?? Task.CompletedTask, Task.Delay(250));
                if (_abortRequested)
                {
                    endMessage = _abortReason;
                }
                else
                {
                    wasError = true;
                    string detail = SnapshotFfmpegTail();
                    int code = -1;
                    try
                    {
                        if (_ffmpeg != null)
                        {
                            using var waitCts = new CancellationTokenSource(2000);
                            await _ffmpeg.WaitForExitAsync(waitCts.Token);
                            code = _ffmpeg.ExitCode;
                        }
                    }
                    catch
                    {
                    }
                    endMessage = "编码器异常退出" + (code >= 0 ? $"（退出码 {code}）" : "") +
                                 (string.IsNullOrEmpty(detail) ? "" : "：" + detail);
                }
            }

            if (wasError && !_abortRequested)
            {
                _log("投屏错误：" + endMessage);
                await TrySendControlErrorAsync(endMessage);
            }
        }
        catch (OperationCanceledException)
        {
            endMessage = _abortRequested ? _abortReason : "投屏已取消";
        }
        catch (Exception ex)
        {
            if (!_abortRequested)
            {
                wasError = true;
                endMessage = "投屏失败：" + ex.Message;
                _log("投屏错误：" + endMessage);
                try
                {
                    await TrySendControlErrorAsync(endMessage);
                }
                catch
                {
                }
            }
        }
        finally
        {
            try
            {
                _linkedCts?.Cancel();
            }
            catch
            {
            }
            Cleanup();
            if (!_endedRaised)
            {
                _endedRaised = true;
                try
                {
                    _ended(endMessage);
                }
                catch
                {
                }
            }
        }
    }

    private async Task ControlReadLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                string? line = await _controlReader.ReadLineAsync(token);
                if (line == null) return;
                line = line.Trim();
                if (line.Length == 0) continue;
                try
                {
                    if (JsonNode.Parse(line) is not JsonObject o) continue;
                    string type = o["type"]?.GetValue<string>() ?? "";
                    if (type == "stats")
                    {
                        _stats(new ReceiverStats
                        {
                            SessionToken = Info.Token,
                            Fps = GetDouble(o, "fps"),
                            Mbps = GetDouble(o, "mbps"),
                            Decoded = GetLong(o, "decoded"),
                            Dropped = GetLong(o, "dropped"),
                            Audio = GetBool(o, "audio"),
                            Width = (int)GetLong(o, "width"),
                            Height = (int)GetLong(o, "height"),
                            LatencyMs = GetDouble(o, "latencyMs"),
                            Codec = o["codec"]?.GetValue<string>() ?? ""
                        });
                    }
                    else if (type == "bye")
                    {
                        return;
                    }
                    else if (type == "input")
                    {
                        if (_settings.AllowInput)
                        {
                            try
                            {
                                RemoteInputInjector.Inject(o);
                            }
                            catch (Exception ex)
                            {
                                _log("远程输入注入失败：" + ex.Message);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log("接收端控制消息解析失败：" + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }
    }

    private void StartEncoder()
    {
        var args = EncoderCommand.Build(_plan);
        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!p.Start()) throw new InvalidOperationException("无法启动 FFmpeg 编码进程");
        _ffmpeg = p;
        _log("编码器命令：" + EncoderCommand.FormatArgs(args));
        _ffmpegReadTask = Task.Run(ReadFfmpegStdoutAsync);
        _ffmpegErrTask = Task.Run(ReadFfmpegStderrAsync);
    }

    private async Task ReadFfmpegStdoutAsync()
    {
        var parser = new AccessUnitParser(_plan.IsHevc);
        var buffer = new byte[256 * 1024];
        var units = new List<AccessUnit>(4);
        int seq = 0;
        long firstArrivalTicks = 0;
        long lastPtsUs = 0;
        bool hasPts = false;

        void SendUnit(AccessUnit unit)
        {
            // Capture the epoch timestamp before the optional pacing wait so the
            // receiver-side latency metric includes sender pacing + TLS/TCP +
            // decode + presentation buffering (everything after encoding).
            long arrivedEpochUs = EpochUs();
            // Send immediately when the encoder emits an AU. PTS follows the
            // arrival wall clock, so no artificial pacing wait is added before
            // transport. The receiver's join/gating logic handles startup and
            // decoder-buffer pressure.
            long ticks = Stopwatch.GetTimestamp();
            if (!hasPts)
            {
                firstArrivalTicks = ticks;
                lastPtsUs = 0;
                hasPts = true;
            }
            else
            {
                long elapsedUs = (long)((ticks - firstArrivalTicks) * 1_000_000.0 / Stopwatch.Frequency);
                lastPtsUs = Math.Max(elapsedUs, lastPtsUs + 1);
            }
            SendVideoRecord(seq, lastPtsUs, unit, arrivedEpochUs);
            seq++;
        }
        try
        {
            Stream stdout = _ffmpeg!.StandardOutput.BaseStream;
            while (!_abortRequested)
            {
                int n = await stdout.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (n <= 0) break;
                parser.Feed(buffer.AsSpan(0, n), units);
                foreach (AccessUnit unit in units)
                {
                    SendUnit(unit);
                }
                units.Clear();
            }
            if (!_abortRequested)
            {
                parser.Finish(units);
                foreach (AccessUnit unit in units)
                {
                    SendUnit(unit);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            if (!_abortRequested) Fatal("视频发送中断：" + ex.Message);
        }
        catch (Exception ex)
        {
            if (!_abortRequested) Fatal("读取编码输出失败：" + ex.Message);
        }
    }

    private async Task ReadFfmpegStderrAsync()
    {
        try
        {
            while (true)
            {
                string? line = await _ffmpeg!.StandardError.ReadLineAsync();
                if (line == null) return;
                line = line.Trim();
                if (line.Length == 0) continue;
                AppendFfmpegTail(line);
                _log("[ffmpeg] " + line);
            }
        }
        catch
        {
        }
    }

    private void AppendFfmpegTail(string line)
    {
        lock (_ffmpegTail)
        {
            if (_ffmpegTail.Length > 0) _ffmpegTail.Append(" | ");
            _ffmpegTail.Append(line);
            if (_ffmpegTail.Length > 800)
                _ffmpegTail.Remove(0, _ffmpegTail.Length - 800);
        }
    }

    private string SnapshotFfmpegTail()
    {
        lock (_ffmpegTail) return _ffmpegTail.ToString();
    }

    private void SendVideoRecord(int frameId, long ptsUs, AccessUnit unit, long senderEpochUs)
    {
        byte[] data = unit.Data;
        int bodyLength = 24 + data.Length;
        var record = new byte[4 + bodyLength];
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(0, 4), bodyLength);
        record[4] = 1; // video
        record[5] = (byte)(unit.Keyframe ? 1 : 0);
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(8, 4), frameId);
        BinaryPrimitives.WriteInt64BigEndian(record.AsSpan(12, 8), ptsUs);
        BinaryPrimitives.WriteInt64BigEndian(record.AsSpan(20, 8), senderEpochUs);
        Buffer.BlockCopy(data, 0, record, 28, data.Length);
        WriteRecord(record);
        _framesSent++;
    }

    private void SendAudioRecord(int unitIndex, long ptsUs, byte[] pcm)
    {
        int bodyLength = 24 + pcm.Length;
        var record = new byte[4 + bodyLength];
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(0, 4), bodyLength);
        record[4] = 2; // audio
        record[5] = 0;
        BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(8, 4), unitIndex);
        BinaryPrimitives.WriteInt64BigEndian(record.AsSpan(12, 8), ptsUs);
        BinaryPrimitives.WriteInt64BigEndian(record.AsSpan(20, 8), EpochUs());
        Buffer.BlockCopy(pcm, 0, record, 28, pcm.Length);
        WriteRecord(record);
        _audioUnitsSent++;
    }

    private void WriteRecord(byte[] record)
    {
        Stream? stream = _mediaStream;
        if (stream == null || _abortRequested) return;
        lock (_sendLock)
        {
            if (_abortRequested) return;
            stream.Write(record, 0, record.Length);
            _bytesSent += record.Length;
        }
    }

    private static long EpochUs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000L;

    private async Task WriteControlAsync(JsonObject json, CancellationToken token)
    {
        await _controlGate.WaitAsync(token);
        try
        {
            await _controlWriter.WriteLineAsync(json.ToJsonString());
            await _controlWriter.FlushAsync(token);
        }
        finally
        {
            _controlGate.Release();
        }
    }

    private async Task TrySendControlErrorAsync(string message)
    {
        try
        {
            using var cts = new CancellationTokenSource(1500);
            var o = new JsonObject { ["type"] = "error", ["message"] = message };
            await WriteControlAsync(o, cts.Token);
        }
        catch
        {
        }
    }

    private void KillFfmpeg()
    {
        Process? p = _ffmpeg;
        if (p == null) return;
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }

    private void Cleanup()
    {
        try
        {
            _audio?.Dispose();
        }
        catch
        {
        }
        KillFfmpeg();
        Process? p = _ffmpeg;
        if (p != null)
        {
            try
            {
                p.WaitForExit(800);
            }
            catch
            {
            }
            try
            {
                p.Dispose();
            }
            catch
            {
            }
        }
        try
        {
            _mediaStream?.Dispose();
        }
        catch
        {
        }
        try
        {
            _mediaClient?.Close();
        }
        catch
        {
        }
        try
        {
            _controlClient.Close();
        }
        catch
        {
        }
        try
        {
            _linkedCts?.Dispose();
        }
        catch
        {
        }
        _log($"会话统计：视频 {_framesSent} 帧 / 音频 {_audioUnitsSent} 单元 / 发送 {_bytesSent / 1024.0 / 1024.0:F1} MiB");
    }

    private static double GetDouble(JsonObject o, string key)
    {
        try
        {
            return o[key]?.GetValue<double>() ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    private static long GetLong(JsonObject o, string key)
    {
        try
        {
            return o[key]?.GetValue<long>() ?? 0;
        }
        catch
        {
            try
            {
                return (long)(o[key]?.GetValue<double>() ?? 0);
            }
            catch
            {
                return 0;
            }
        }
    }

    private static bool GetBool(JsonObject o, string key)
    {
        try
        {
            return o[key]?.GetValue<bool>() ?? false;
        }
        catch
        {
            return false;
        }
    }
}
