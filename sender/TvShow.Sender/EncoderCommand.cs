using System.Drawing;
using Microsoft.Win32;
using System.Windows.Forms;

namespace TvShow.Sender;

internal sealed class StreamPlan
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int NativeWidth { get; init; }
    public int NativeHeight { get; init; }
    public int Fps { get; init; }
    public int BitrateMbps { get; init; }
    public bool Scaled { get; init; }
    public bool IsHevc { get; init; }
    public bool IsAmf { get; init; }
    public string Encoder { get; init; } = "";
    public bool TestPattern { get; init; }
    public bool DrawMouse { get; init; } = true;
    public int CaptureOutputIndex { get; init; }
    public string PcName { get; init; } = Environment.MachineName;
}

internal static class StreamPlanner
{
    public static Point GetNativeDesktopSize()
    {
        Rectangle bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        return new Point(Math.Max(2, bounds.Width & ~1), Math.Max(2, bounds.Height & ~1));
    }

    public static string DetectGraphicsAdapters()
    {
        var names = new List<string>();
        try
        {
            using var baseKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (baseKey != null)
            {
                foreach (string sub in baseKey.GetSubKeyNames())
                {
                    if (!sub.All(char.IsDigit)) continue;
                    using var key = baseKey.OpenSubKey(sub);
                    string? desc = key?.GetValue("DriverDesc") as string;
                    if (!string.IsNullOrWhiteSpace(desc)) names.Add(desc.Trim());
                }
            }
        }
        catch
        {
        }
        return string.Join(" / ", names.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    public static StreamPlan BuildPlan(SessionSettings settings, ReceiverHello receiver, string gpuNames)
    {
        Point native;
        int width, height, fps;

        if (settings.TestPattern)
        {
            width = 3840;
            height = 2160;
            fps = 60;
            native = new Point(width, height);
        }
        else
        {
            fps = settings.Fps == 30 ? 30 : 60;
            native = settings.VirtualDisplay is { } virtualDisplay
                ? new Point(virtualDisplay.EffectiveWidth, virtualDisplay.EffectiveHeight)
                : GetNativeDesktopSize();
            (width, height) = settings.Output switch
            {
                OutputMode.Uhd4K => (3840, 2160),
                OutputMode.Qhd1440p => (2560, 1440),
                OutputMode.FullHd1080p => (1920, 1080),
                _ => (native.X, native.Y)
            };
        }
        width &= ~1;
        height &= ~1;
        bool scaled = width != native.X || height != native.Y;

        bool highRes = height > 1440 || (height == 1440 && width > 1920);
        // Compatibility fallback for 1080p TVs / TV boxes: in Auto codec mode
        // with a preset high-resolution output, negotiate down to 1080p60 when
        // the receiver advertises neither HEVC 4K nor H.264 4K hardware decoding.
        if (settings.Codec == CodecPreference.Auto && highRes &&
            settings.Output != OutputMode.Native &&
            !receiver.Hevc4k && !receiver.H264_4k)
        {
            width = 1920;
            height = 1080;
            scaled = true;
            highRes = false;
        }
        bool wantHevc;
        switch (settings.Codec)
        {
            case CodecPreference.Hevc:
                if (!receiver.Hevc4k)
                    throw new InvalidOperationException("电视端不支持 HEVC 4K60 硬件解码，请改用 H.264 或 1080p");
                wantHevc = true;
                break;
            case CodecPreference.H264:
                wantHevc = false;
                break;
            default:
                wantHevc = highRes && receiver.Hevc4k;
                if (highRes && !wantHevc && !receiver.H264_4k)
                    throw new InvalidOperationException("电视端不支持 4K 硬件解码（HEVC / H.264）");
                break;
        }
        if (wantHevc && !receiver.Hevc4k)
            throw new InvalidOperationException("电视端不支持 HEVC 4K60 硬件解码");
        if (!wantHevc && highRes && !receiver.H264_4k)
            throw new InvalidOperationException("电视端不支持 H.264 4K 硬件解码，请尝试自动或 HEVC 编码");

        bool isAmd = gpuNames.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                     gpuNames.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
        string encoder = isAmd
            ? (wantHevc ? "hevc_amf" : "h264_amf")
            : (wantHevc ? "libx265" : "libx264");
        string pcName = Environment.MachineName + (settings.TestPattern ? " · 4K60 测试图卡"
            : settings.VirtualDisplay != null ? " · 外置显示器" : "");
        int captureOutputIndex = 0;
        if (!settings.TestPattern && settings.VirtualDisplay is { } virtualOptions)
        {
            captureOutputIndex = VirtualDisplayManager.Ensure(virtualOptions);
        }

        return new StreamPlan
        {
            Width = width,
            Height = height,
            NativeWidth = native.X,
            NativeHeight = native.Y,
            Fps = fps,
            BitrateMbps = Math.Clamp(settings.BitrateMbps, 5, 120),
            Scaled = scaled,
            IsHevc = wantHevc,
            IsAmf = isAmd,
            Encoder = encoder,
            TestPattern = settings.TestPattern,
            DrawMouse = settings.DrawMouse,
            CaptureOutputIndex = captureOutputIndex,
            PcName = pcName
        };
    }
}

internal static class EncoderCommand
{
    private const string ColorTail =
        "format=nv12,setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=limited";

    public static List<string> Build(StreamPlan plan)
    {
        var a = new List<string>
        {
            "-hide_banner", "-loglevel", "warning", "-nostats", "-nostdin"
        };

        if (plan.TestPattern)
        {
            a.Add("-re");
            a.Add("-f");
            a.Add("lavfi");
            a.Add("-i");
            a.Add($"testsrc2=size={plan.Width}x{plan.Height}:rate={plan.Fps},format=bgra");
            a.Add("-vf");
            a.Add("scale=out_color_matrix=bt709:out_range=tv:flags=bicubic," + ColorTail);
        }
        else
        {
            string capture = $"ddagrab=output_idx={plan.CaptureOutputIndex}:framerate={plan.Fps}:draw_mouse={(plan.DrawMouse ? 1 : 0)}:output_fmt=bgra,hwdownload,format=bgra,";
            string color;
            if (plan.Scaled)
            {
                color = $"scale={plan.Width}:{plan.Height}:force_original_aspect_ratio=decrease:force_divisible_by=2:flags=lanczos:out_color_matrix=bt709:out_range=tv," +
                        $"pad={plan.Width}:{plan.Height}:(ow-iw)/2:(oh-ih)/2:black,setsar=1," + ColorTail;
            }
            else
            {
                color = "scale=out_color_matrix=bt709:out_range=tv:flags=bicubic," + ColorTail;
            }
            a.Add("-filter_complex");
            a.Add(capture + color);
        }

        string rate = $"{plan.BitrateMbps}M";
        string gop = plan.Fps.ToString();
        a.Add("-an");
        a.Add("-c:v");
        a.Add(plan.Encoder);

        if (plan.IsAmf)
        {
            a.AddRange(new[]
            {
                "-usage", "lowlatency",
                "-quality", "speed",
                "-rc", "cbr",
                "-b:v", rate, "-maxrate", rate, "-bufsize", rate,
                "-g", gop,
                "-bf", "0",
                "-filler_data", "0",
                "-async_depth", "1",
                "-aud", "1",
                "-forced_idr", "1",
                // h264_amf ignores -g for the IDR interval on the tested
                // driver (only one IDR for the whole session), which prevents
                // the receiver from joining/recovering. Force a key frame
                // every second in FFmpeg's generic layer as well.
                "-force_key_frames", "expr:gte(t,n_forced*1)",
                "-pix_fmt", "nv12"
            });
            if (plan.IsHevc)
            {
                a.AddRange(new[]
                {
                    "-profile:v", "main",
                    "-level", HevcLevel(plan.Height, plan.Fps),
                    "-profile_tier", "high"
                });
            }
            else
            {
                a.AddRange(new[]
                {
                    "-profile:v", "high",
                    "-level", H264Level(plan.Height, plan.Fps)
                });
            }
        }
        else if (plan.Encoder == "libx264")
        {
            a.AddRange(new[]
            {
                "-preset", "ultrafast",
                "-tune", "zerolatency",
                "-profile:v", "high",
                "-level", H264Level(plan.Height, plan.Fps),
                "-pix_fmt", "yuv420p",
                "-g", gop,
                "-b:v", rate, "-maxrate", rate, "-bufsize", rate,
                "-x264-params", $"keyint={gop}:min-keyint={gop}:scenecut=0:aud=1:nal-hrd=cbr:force-cfr=1"
            });
        }
        else
        {
            a.AddRange(new[]
            {
                "-preset", "ultrafast",
                "-tune", "zerolatency",
                "-profile:v", "main",
                "-level", HevcLevel(plan.Height, plan.Fps),
                "-pix_fmt", "yuv420p",
                "-g", gop,
                "-b:v", rate, "-maxrate", rate, "-bufsize", rate,
                "-x265-params", $"keyint={gop}:min-keyint={gop}:scenecut=0:aud=1:repeat-headers=1:log-level=error"
            });
        }

        a.Add("-f");
        a.Add(plan.IsHevc ? "hevc" : "h264");
        a.Add("pipe:1");
        return a;
    }

    private static string H264Level(int height, int fps)
    {
        if (height >= 2160) return fps > 30 ? "5.2" : "5.1";
        if (height >= 1440) return fps > 30 ? "5.0" : "4.1";
        return fps > 30 ? "4.2" : "4.0";
    }

    private static string HevcLevel(int height, int fps)
    {
        if (height >= 2160) return fps > 30 ? "5.1" : "5.0";
        if (height >= 1440) return fps > 30 ? "5.0" : "4.1";
        return fps > 30 ? "4.1" : "4.0";
    }

    public static string? FindFfmpeg()
    {
        string baseDir = AppContext.BaseDirectory;
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? baseDir;
        string[] candidates =
        {
            Path.Combine(exeDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(exeDir, "ffmpeg", "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe")
        };
        foreach (string c in candidates)
            if (File.Exists(c)) return c;

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch
                {
                }
            }
        }
        return null;
    }

    public static string FormatArgs(IEnumerable<string> args)
    {
        return string.Join(" ", args.Select(x => x.Any(char.IsWhiteSpace) || x.Contains('"')
            ? "\"" + x.Replace("\"", "\\\"") + "\"" : x));
    }
}
