namespace TvShow.Sender;

public enum CodecPreference
{
    Auto,
    H264,
    Hevc
}

public enum OutputMode
{
    Uhd4K,
    Native,
    Qhd1440p,
    FullHd1080p
}

public enum VirtualDisplayPlacement
{
    Right,
    Left,
    Above,
    Below
}

/// <summary>
/// A Windows virtual monitor used as an extended desktop for casting.
/// Width/Height are the landscape base size; portrait swaps the effective size.
/// </summary>
public sealed record VirtualDisplayOptions(
    int Width,
    int Height,
    int RefreshHz,
    bool Portrait = false,
    VirtualDisplayPlacement Placement = VirtualDisplayPlacement.Right)
{
    public int EffectiveWidth => Portrait ? Height : Width;
    public int EffectiveHeight => Portrait ? Width : Height;
}

public sealed record SessionSettings(
    bool TestPattern,
    OutputMode Output,
    int Fps,
    CodecPreference Codec,
    int BitrateMbps,
    bool AudioEnabled,
    bool DrawMouse,
    string? AudioDeviceId = null,
    bool VideoFirst = false,
    bool AllowInput = false,
    VirtualDisplayOptions? VirtualDisplay = null);

public sealed record ReceiverHello(
    string Device,
    bool Hevc4k,
    bool H264_4k,
    bool Hevc1080,
    bool H264_1080,
    int DisplayWidth,
    int DisplayHeight);

public sealed class SessionInfo
{
    public string Token { get; init; } = "";
    public string PcName { get; init; } = "";
    public string Codec { get; init; } = "h264";
    public int Width { get; init; }
    public int Height { get; init; }
    public int Fps { get; init; }
    public int Bitrate { get; init; }
    public bool Audio { get; init; }
    public int AudioRate { get; init; } = 48000;
    public int AudioChannels { get; init; } = 2;
    public int AudioBits { get; init; } = 16;
    public int MediaPort { get; init; } = 47801;
    public int HttpPort { get; init; } = 47890;
    public bool Scaled { get; init; }
    public string Encoder { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public string ReceiverDevice { get; init; } = "";

    public bool IsHevc => string.Equals(Codec, "hevc", StringComparison.OrdinalIgnoreCase);
    public string CodecLabel => IsHevc ? "HEVC" : "H.264";
}

public sealed class ReceiverStats
{
    public string SessionToken { get; init; } = "";
    public double Fps { get; init; }
    public double Mbps { get; init; }
    public long Decoded { get; init; }
    public long Dropped { get; init; }
    public bool Audio { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double LatencyMs { get; init; }
    public string Codec { get; init; } = "";
}
