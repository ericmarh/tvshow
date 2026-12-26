using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace TvShow.Sender;

internal sealed record AudioDeviceInfo(string Id, string Name);

internal static class AudioDeviceCatalog
{
    public static (List<AudioDeviceInfo> Devices, string? SystemDefaultId) GetRenderDevices()
    {
        var result = new List<AudioDeviceInfo>();
        string? defaultId = null;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                defaultId = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID;
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    result.Add(new AudioDeviceInfo(device.ID, device.FriendlyName));
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
        return (result, defaultId);
    }

    public static string? PickDefaultDeviceId(List<AudioDeviceInfo> devices, string? systemDefaultId)
    {
        if (devices.Count == 0) return null;
        AudioDeviceInfo? systemDefault = devices.FirstOrDefault(d => d.Id == systemDefaultId);
        if (systemDefault != null && !LooksDigitalOnly(systemDefault.Name)) return systemDefault.Id;
        AudioDeviceInfo? preferred = devices.FirstOrDefault(d =>
            d.Name.Contains("扬声器", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("Speakers", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("USB Audio", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("Headphone", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("耳机", StringComparison.OrdinalIgnoreCase));
        if (preferred != null) return preferred.Id;
        AudioDeviceInfo? nonDigital = devices.FirstOrDefault(d => !LooksDigitalOnly(d.Name));
        return (nonDigital ?? systemDefault ?? devices[0]).Id;
    }

    private static bool LooksDigitalOnly(string name) =>
        name.Contains("Digital Output", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("SPDIF", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("S/PDIF", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("数字输出", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Thread-safe ring of interleaved IEEE-float frames captured from WASAPI loopback.</summary>
internal sealed class LoopbackAudioSource : IDisposable
{
    private readonly object _lock = new();
    private readonly WasapiLoopbackCapture? _capture;
    private float[] _ring = Array.Empty<float>();
    private int _capacityFrames;
    private int _readPos;
    private int _writePos;
    private int _countFrames;
    private bool _running;
    private readonly int _channels;
    private readonly int _sampleRate;
    private readonly int _bitsPerSample;
    private readonly int _encoding;

    public Action<string>? Log { get; set; }
    public string DeviceName { get; }
    public int Channels => _channels;
    public int SampleRate => _sampleRate;
    public int AvailableFrames
    {
        get
        {
            lock (_lock) return _countFrames;
        }
    }

    public LoopbackAudioSource(string? deviceId = null)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? device = null;
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            try
            {
                foreach (MMDevice candidate in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                {
                    if (candidate.ID == deviceId)
                    {
                        device = candidate;
                        break;
                    }
                }
            }
            catch
            {
            }
        }
        device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        DeviceName = device.FriendlyName;
        var capture = new WasapiLoopbackCapture(device);
        _capture = capture;
        var format = capture.WaveFormat;
        _channels = Math.Max(1, format.Channels);
        _sampleRate = Math.Max(8000, format.SampleRate);
        _bitsPerSample = format.BitsPerSample;
        _encoding = (int)format.Encoding;
        if (_encoding == (int)WaveFormatEncoding.Extensible)
            _encoding = _bitsPerSample == 32 ? (int)WaveFormatEncoding.IeeeFloat : (int)WaveFormatEncoding.Pcm;

        _capacityFrames = _sampleRate * 2;
        _ring = new float[_capacityFrames * _channels];
        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += OnRecordingStopped;
    }

    public void Start()
    {
        var capture = _capture ?? throw new InvalidOperationException("没有可用的系统音频采集设备");
        _running = true;
        capture.StartRecording();
        Log?.Invoke($"系统声音：{DeviceName} · {_sampleRate} Hz · {_channels} 声道 · {_bitsPerSample}-bit");
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (!_running || e.BytesRecorded <= 0) return;
        try
        {
            int sampleBytes = Math.Max(1, _bitsPerSample / 8);
            int totalSamples = e.BytesRecorded / sampleBytes;
            int frames = totalSamples / _channels;
            if (frames <= 0) return;
            var samples = new float[frames * _channels];
            byte[] buf = e.Buffer;
            if (_encoding == (int)WaveFormatEncoding.IeeeFloat && _bitsPerSample == 32)
            {
                Buffer.BlockCopy(buf, 0, samples, 0, frames * _channels * 4);
            }
            else if (_encoding == (int)WaveFormatEncoding.Pcm && _bitsPerSample == 16)
            {
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BitConverter.ToInt16(buf, i * 2) / 32768f;
            }
            else if (_encoding == (int)WaveFormatEncoding.Pcm && _bitsPerSample == 24)
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    int o = i * 3;
                    int v = buf[o] | (buf[o + 1] << 8) | ((sbyte)buf[o + 2] << 16);
                    samples[i] = v / 8388608f;
                }
            }
            else if (_encoding == (int)WaveFormatEncoding.Pcm && _bitsPerSample == 32)
            {
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = BitConverter.ToInt32(buf, i * 4) / 2147483648f;
            }
            else if (_encoding == (int)WaveFormatEncoding.Pcm && _bitsPerSample == 8)
            {
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = (buf[i] - 128) / 128f;
            }
            else
            {
                Log?.Invoke($"暂不支持的音频格式 {_encoding}/{_bitsPerSample}-bit，已发送静音");
                return;
            }
            Append(samples, frames);
        }
        catch (Exception ex)
        {
            Log?.Invoke("音频采集回调异常：" + ex.Message);
        }
    }

    private void Append(float[] samples, int frames)
    {
        lock (_lock)
        {
            int cap = _capacityFrames;
            int ch = _channels;
            if (frames >= cap)
            {
                int srcFrame = frames - cap;
                Array.Copy(samples, srcFrame * ch, _ring, 0, cap * ch);
                _readPos = 0;
                _writePos = 0;
                _countFrames = cap;
                return;
            }
            int w = _writePos;
            int remaining = frames;
            int src = 0;
            while (remaining > 0)
            {
                int first = Math.Min(remaining, cap - w);
                Array.Copy(samples, src * ch, _ring, w * ch, first * ch);
                w = (w + first) % cap;
                src += first;
                remaining -= first;
            }
            _writePos = w;
            int overflow = Math.Max(0, _countFrames + frames - cap);
            if (overflow > 0) _readPos = (_readPos + overflow) % cap;
            _countFrames = Math.Min(cap, _countFrames + frames);
        }
    }

    /// <summary>Reads at most maxFrames interleaved source frames; returns frames actually copied.</summary>
    public int Read(float[] dest, int maxFrames)
    {
        lock (_lock)
        {
            int ch = _channels;
            int cap = _capacityFrames;
            int frames = Math.Min(maxFrames, _countFrames);
            int remaining = frames;
            int dst = 0;
            int r = _readPos;
            while (remaining > 0)
            {
                int first = Math.Min(remaining, cap - r);
                Array.Copy(_ring, r * ch, dest, dst * ch, first * ch);
                r = (r + first) % cap;
                dst += first;
                remaining -= first;
            }
            _readPos = r;
            _countFrames -= frames;
            return frames;
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null && _running)
            Log?.Invoke("系统声音采集停止：" + e.Exception.Message);
    }

    public void Stop()
    {
        WasapiLoopbackCapture? cap = _capture;
        if (cap == null) return;
        _running = false;
        cap.DataAvailable -= OnDataAvailable;
        cap.RecordingStopped -= OnRecordingStopped;
        try
        {
            cap.StopRecording();
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        Stop();
        try
        {
            _capture?.Dispose();
        }
        catch
        {
        }
    }
}

/// <summary>
/// Captures the Windows render endpoint and emits a continuous 48 kHz / stereo /
/// 16-bit PCM stream as 20 ms units. Silence is filled in when nothing is playing,
/// so the receiver's audio-master clock never stalls.
/// </summary>
internal sealed class AudioLoopbackFeeder : IDisposable
{
    public const int OutRate = 48000;
    public const int OutFrames = 960;          // 20 ms
    public const int OutBytes = OutFrames * 4;
    public const int UnitPtsUs = 20000;

    private readonly Action<int, long, byte[]> _send;
    private readonly Action<string> _log;
    private readonly Action<string> _error;
    private readonly CancellationToken _token;
    private readonly string? _deviceId;
    private LoopbackAudioSource? _source;
    private Thread? _thread;

    public string DeviceName { get; private set; } = "";

    public AudioLoopbackFeeder(Action<int, long, byte[]> send, Action<string> log,
        Action<string> error, CancellationToken token, string? deviceId = null)
    {
        _send = send;
        _log = log;
        _error = error;
        _token = token;
        _deviceId = deviceId;
    }

    public void Start()
    {
        var source = new LoopbackAudioSource(_deviceId) { Log = _log };
        _source = source;
        DeviceName = source.DeviceName;
        source.Start();
        _log($"系统音频采集：{source.DeviceName}，{source.SampleRate} Hz / {source.Channels} 声道 → 48 kHz 立体声 PCM");
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "TVShow.AudioFeeder",
            Priority = ThreadPriority.AboveNormal
        };
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            var source = _source!;
            int srcRate = source.SampleRate;
            int srcChannels = source.Channels;
            int prebufferFrames = srcRate * 40 / 1000;
            var wait = Stopwatch.StartNew();
            while (source.AvailableFrames < prebufferFrames &&
                   wait.ElapsedMilliseconds < 180 && !_token.IsCancellationRequested)
                Thread.Sleep(3);

            long t0 = Stopwatch.GetTimestamp();
            var window = new List<float>(4096);
            double phase = 0;
            bool fastPath = srcRate == OutRate && srcChannels == 2;
            int chunk = 0;
            double meterEnergy = 0;
            long meterSamples = 0;
            while (!_token.IsCancellationRequested)
            {
                WaitUntil(t0, chunk * 20.0, _token);
                if (_token.IsCancellationRequested) break;
                byte[] pcm = fastPath
                    ? BuildFastChunk(source)
                    : BuildResampledChunk(source, srcRate, srcChannels, ref phase, window);
                for (int i = 0; i + 1 < pcm.Length; i += 2)
                {
                    int s = (short)((pcm[i] & 0xFF) | (pcm[i + 1] << 8));
                    meterEnergy += (long)s * s;
                    meterSamples++;
                }
                _send(chunk, chunk * (long)UnitPtsUs, pcm);
                chunk++;
                if (chunk % 50 == 0 && meterSamples > 0)
                {
                    double rms = Math.Sqrt(meterEnergy / meterSamples) / 32768.0;
                    _log($"[audio] 回环输入 RMS={rms:F4} · 源环形缓冲剩余 {source.AvailableFrames} 帧（{(rms > 0.001 ? "非静音" : "静音")}）");
                    meterEnergy = 0;
                    meterSamples = 0;
                }
            }
        }
        catch (Exception ex)
        {
            if (!_token.IsCancellationRequested)
                _error("系统音频采集失败：" + ex.Message);
        }
    }

    private static byte[] BuildFastChunk(LoopbackAudioSource source)
    {
        var pcm = new byte[OutBytes];
        var src = new float[OutFrames * 2];
        int got = source.Read(src, OutFrames);
        if (got <= 0) return pcm;
        int samples = got * 2;
        for (int i = 0; i < samples; i++)
        {
            int s = (int)MathF.Round(Math.Clamp(src[i], -1f, 1f) * 32767f);
            if (s > 32767) s = 32767;
            if (s < -32768) s = -32768;
            pcm[i * 2] = (byte)(s & 0xFF);
            pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return pcm;
    }

    private static byte[] BuildResampledChunk(LoopbackAudioSource source, int srcRate, int srcChannels,
        ref double phase, List<float> window)
    {
        double step = srcRate / (double)OutRate;
        int needed = (int)Math.Ceiling(phase + step * (OutFrames - 1)) + 2;
        int have = window.Count / 2;
        if (have < needed)
        {
            int request = needed - have;
            var raw = new float[request * srcChannels];
            int got = source.Read(raw, request);
            for (int f = 0; f < got; f++)
            {
                DownmixFrame(raw, f * srcChannels, srcChannels, out float l, out float r);
                window.Add(l);
                window.Add(r);
            }
            for (int f = got; f < request; f++)
            {
                window.Add(0f);
                window.Add(0f);
            }
        }

        var pcm = new byte[OutBytes];
        int windowFrames = window.Count / 2;
        for (int i = 0; i < OutFrames; i++)
        {
            double pos = phase + i * step;
            int idx = Math.Min((int)pos, Math.Max(0, windowFrames - 1));
            int next = Math.Min(idx + 1, Math.Max(0, windowFrames - 1));
            float frac = (float)(pos - idx);
            float l = window[idx * 2] * (1 - frac) + window[next * 2] * frac;
            float r = window[idx * 2 + 1] * (1 - frac) + window[next * 2 + 1] * frac;
            WriteSample(pcm, i * 4, l);
            WriteSample(pcm, i * 4 + 2, r);
        }

        double advance = phase + step * OutFrames;
        int consumed = (int)Math.Floor(advance);
        phase = advance - consumed;
        int remove = Math.Min(consumed, windowFrames) * 2;
        if (remove > 0) window.RemoveRange(0, remove);
        return pcm;
    }

    private static void DownmixFrame(float[] raw, int o, int channels, out float l, out float r)
    {
        if (channels == 1)
        {
            l = r = raw[o];
        }
        else
        {
            l = raw[o];
            r = raw[o + 1];
            if (channels >= 6)
            {
                float c = raw[o + 2], lfe = raw[o + 3], ls = raw[o + 4], rs = raw[o + 5];
                l += 0.7071f * c + 0.5f * lfe + 0.7071f * ls;
                r += 0.7071f * c + 0.5f * lfe + 0.7071f * rs;
                for (int cidx = 6; cidx < channels; cidx++)
                {
                    l += 0.35f * raw[o + cidx];
                    r += 0.35f * raw[o + cidx];
                }
            }
            else
            {
                for (int cidx = 2; cidx < channels; cidx++)
                {
                    l += 0.5f * raw[o + cidx];
                    r += 0.5f * raw[o + cidx];
                }
            }
        }
        l = Math.Clamp(l, -1f, 1f);
        r = Math.Clamp(r, -1f, 1f);
    }

    private static void WriteSample(byte[] pcm, int offset, float sample)
    {
        int s = (int)MathF.Round(Math.Clamp(sample, -1f, 1f) * 32767f);
        if (s > 32767) s = 32767;
        if (s < -32768) s = -32768;
        pcm[offset] = (byte)(s & 0xFF);
        pcm[offset + 1] = (byte)((s >> 8) & 0xFF);
    }

    private static void WaitUntil(long startTicks, double targetMs, CancellationToken token)
    {
        long target = startTicks + (long)(targetMs * Stopwatch.Frequency / 1000.0);
        while (!token.IsCancellationRequested)
        {
            double remainingMs = (target - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
            if (remainingMs <= 0) return;
            if (remainingMs > 2.0) Thread.Sleep(1);
            else Thread.SpinWait(200);
        }
    }

    public void Stop()
    {
        try
        {
            _source?.Stop();
        }
        catch
        {
        }
        if (_thread != null && Thread.CurrentThread != _thread && _thread.IsAlive)
            _thread.Join(600);
    }

    public void Dispose()
    {
        Stop();
        try
        {
            _source?.Dispose();
        }
        catch
        {
        }
    }
}
