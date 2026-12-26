using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;

namespace TvShow.Sender;

public sealed class MainForm : Form
{
    private static readonly int[] BitrateChoices = { 20, 30, 40, 60, 80 };

    private readonly bool _optTestPattern;
    private readonly bool _optNoStart;
    private readonly string? _optOutput;
    private readonly string? _optCodec;
    private readonly int _optFps;
    private readonly int _optBitrate;
    private readonly bool _optVideoFirst;
    private readonly bool _optAllowInput;
    private readonly string? _optVirtualDisplay;
    private readonly bool _optVdPortrait;
    private readonly string? _optVdPosition;
    private readonly string? _optAudioDevice;
    private readonly int? _optControlPort;
    private readonly int? _optMediaPort;
    private readonly int? _optHttpPort;
    private readonly string _gpuNames;
    private readonly bool _isAmd;
    private readonly string _ffmpegPath;
    private readonly string _apkPath;
    private readonly string? _logFilePath;
    private readonly object _fileLock = new();
    private StreamWriter? _logWriter;
    private readonly ToolTip _toolTip = new();
    private readonly SenderServer _server;
    private bool _initializing = true;
    private bool _startingOrStopping;
    private bool _closing;
    private bool _userSettingsEnabled = true;
    private SessionSettings _currentSettings = new(false, OutputMode.Uhd4K, 60, CodecPreference.Auto, 40, true, true);
    private sealed class SessionUiState
    {
        public SessionInfo Info;
        public bool Started;
        public ReceiverStats? Stats;
        public SessionUiState(SessionInfo info) { Info = info; }
    }
    private readonly Dictionary<string, SessionUiState> _uiSessions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _endedTokens = new(StringComparer.Ordinal);
    private VirtualDisplayOptions _virtualDisplayOptions = new(1920, 1080, 60);

    private StatusChip _statusChip = null!;
    private Label _displayLabel = null!;
    private Label _encoderBadge = null!;
    private DarkComboBox _outputCombo = null!;
    private DarkComboBox _fpsCombo = null!;
    private DarkComboBox _codecCombo = null!;
    private DarkComboBox _bitrateCombo = null!;
    private DarkComboBox _audioDeviceCombo = null!;
    private List<AudioDeviceInfo> _audioDevices = new();
    private CheckBox _audioCheck = null!;
    private CheckBox _mouseCheck = null!;
    private CheckBox _lowLatencyCheck = null!;
    private CheckBox _inputCheck = null!;
    private CheckBox _virtualDisplayCheck = null!;
    private TextBox _controlPortBox = null!;
    private TextBox _mediaPortBox = null!;
    private TextBox _httpPortBox = null!;
    private LinkLabel _virtualParamsLink = null!;
    private CheckBox _testCheck = null!;
    private Label _scaleHint = null!;
    private TableLayoutPanel _settingsBody = null!;
    private Button _shareButton = null!;
    private Button _copyButton = null!;
    private Label _actionHint = null!;
    private TextBox _logBox = null!;
    private TextBox _urlBox = null!;
    private Label _liveHeadline = null!;
    private Label _liveSub = null!;
    private Label _metricFps = null!;
    private Label _metricMbps = null!;
    private Label _metricDrops = null!;
    private Label _metricVideo = null!;
    private Label _metricAudio = null!;
    private Label _metricClient = null!;
    private ThroughputBar _throughputBar = null!;
    private Label _throughputText = null!;

    public MainForm(string[] args)
    {
        _optTestPattern = args.Contains("--test-pattern", StringComparer.OrdinalIgnoreCase);
        _optNoStart = args.Contains("--no-start", StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--log") _logFilePath = args[i + 1];
            if (args[i].StartsWith("--log=", StringComparison.Ordinal))
                _logFilePath = args[i]["--log=".Length..];
        }
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--output" when i + 1 < args.Length: _optOutput = args[++i].ToLowerInvariant(); break;
                case "--codec" when i + 1 < args.Length: _optCodec = args[++i].ToLowerInvariant(); break;
                case "--fps" when i + 1 < args.Length && int.TryParse(args[i + 1], out int f): _optFps = f; i++; break;
                case "--bitrate" when i + 1 < args.Length && int.TryParse(args[i + 1], out int b): _optBitrate = b; i++; break;
                case "--video-first": _optVideoFirst = true; break;
                case "--allow-input": _optAllowInput = true; break;
                case "--virtual-display" when i + 1 < args.Length: _optVirtualDisplay = args[++i]; break;
                case "--vd-portrait": _optVdPortrait = true; break;
                case "--vd-position" when i + 1 < args.Length: _optVdPosition = args[++i].ToLowerInvariant(); break;
                case "--audio-device" when i + 1 < args.Length: _optAudioDevice = args[++i]; break;
                case "--control-port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int cp): _optControlPort = cp; i++; break;
                case "--media-port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int mp): _optMediaPort = mp; i++; break;
                case "--http-port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int hp): _optHttpPort = hp; i++; break;
            }
        }
        _logFilePath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TVShow", "sender.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logFilePath)!);
            _logWriter = new StreamWriter(_logFilePath, append: true, new UTF8Encoding(false)) { AutoFlush = true };
        }
        catch
        {
            _logWriter = null;
            _logFilePath = null;
        }

        _gpuNames = StreamPlanner.DetectGraphicsAdapters();
        _isAmd = _gpuNames.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                 _gpuNames.Contains("Radeon", StringComparison.OrdinalIgnoreCase);
        _ffmpegPath = EncoderCommand.FindFfmpeg() ?? Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        _apkPath = FindReceiverApk();

        BuildUi();
        InitializeSettings();
        _server = new SenderServer(GetCurrentSettings, _ffmpegPath, _apkPath, _gpuNames);
        _server.Log += msg => RunOnUi(() => AppendLog(msg));
        VirtualDisplayManager.LogSink = msg => RunOnUi(() => AppendLog(msg));
        Application.ApplicationExit += (_, _) => VirtualDisplayManager.Remove();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => VirtualDisplayManager.Remove();
        _server.SessionPending += info => RunOnUi(() => HandlePending(info));
        _server.StreamingStarted += info => RunOnUi(() => HandleStreamingStarted(info));
        _server.SessionEnded += (info, reason) => RunOnUi(() => HandleSessionEnded(info, reason));
        _server.StatsReceived += stats => RunOnUi(() => HandleStats(stats));

        Shown += async (_, _) => await OnShownAsync();
        FormClosing += OnFormClosingHandler;
        _initializing = false;
        UpdateSettingsUi();
    }

    private string FindReceiverApk()
    {
        string exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(exeDir, "tvshow-receiver.apk"),
            Path.Combine(baseDir, "tvshow-receiver.apk"),
            Path.Combine(exeDir, "..", "..", "..", "..", "dist", "tvshow-receiver.apk"),
            Path.Combine(baseDir, "..", "..", "..", "..", "dist", "tvshow-receiver.apk"),
            Path.Combine(exeDir, "..", "tvshow-receiver.apk"),
            Path.Combine(baseDir, "..", "tvshow-receiver.apk")
        };
        foreach (string candidate in candidates)
        {
            try
            {
                string full = Path.GetFullPath(candidate);
                if (File.Exists(full)) return full;
            }
            catch
            {
            }
        }
        return Path.Combine(exeDir, "tvshow-receiver.apk");
    }

    private SessionSettings ReadSettings()
    {
        OutputMode output = _outputCombo.SelectedIndex switch
        {
            1 => OutputMode.Native,
            2 => OutputMode.Qhd1440p,
            3 => OutputMode.FullHd1080p,
            _ => OutputMode.Uhd4K
        };
        int fps = _fpsCombo.SelectedIndex == 1 ? 30 : 60;
        CodecPreference codec = _codecCombo.SelectedIndex switch
        {
            1 => CodecPreference.H264,
            2 => CodecPreference.Hevc,
            _ => CodecPreference.Auto
        };
        int bitrate = BitrateChoices[Math.Clamp(_bitrateCombo.SelectedIndex, 0, BitrateChoices.Length - 1)];
        string? audioDeviceId = _audioDeviceCombo.SelectedIndex >= 0 &&
                                _audioDeviceCombo.SelectedIndex < _audioDevices.Count
            ? _audioDevices[_audioDeviceCombo.SelectedIndex].Id
            : null;
        return new SessionSettings(_testCheck.Checked, output, fps, codec, bitrate,
            _audioCheck.Checked, _mouseCheck.Checked, audioDeviceId, _lowLatencyCheck.Checked,
            _inputCheck.Checked, _virtualDisplayCheck.Checked ? _virtualDisplayOptions : null);
    }

    private SessionSettings GetCurrentSettings() => _currentSettings;

    private void InitializeSettings()
    {
        _initializing = true;
        _outputCombo.SelectedIndex = _optOutput switch
        {
            "native" => 1,
            "2k" => 2,
            "1080p" => 3,
            _ => 0
        };
        _fpsCombo.SelectedIndex = _optFps == 30 ? 1 : 0;
        _codecCombo.SelectedIndex = _optCodec switch
        {
            "h264" => 1,
            "hevc" => 2,
            _ => 0
        };
        _bitrateCombo.SelectedIndex = 2;
        if (_optBitrate > 0)
        {
            int idx = Array.FindIndex(BitrateChoices, x => x == _optBitrate);
            if (idx >= 0) _bitrateCombo.SelectedIndex = idx;
        }
        _audioCheck.Checked = true;
        _mouseCheck.Checked = true;
        _lowLatencyCheck.Checked = _optVideoFirst;
        _inputCheck.Checked = _optAllowInput;
        if (!string.IsNullOrWhiteSpace(_optVirtualDisplay) &&
            TryParseVirtualDisplay(_optVirtualDisplay, out int vw, out int vh, out int vhz))
        {
            _virtualDisplayOptions = new VirtualDisplayOptions(vw, vh, vhz, _optVdPortrait,
                ParseVirtualPlacement(_optVdPosition));
            _virtualDisplayCheck.Checked = true;
        }
        UpdateVirtualDisplayCheckText();
        _testCheck.Checked = _optTestPattern;
        _controlPortBox.Text = (_optControlPort ?? SenderServer.DefaultControlPort).ToString();
        _mediaPortBox.Text = (_optMediaPort ?? SenderServer.DefaultMediaPort).ToString();
        _httpPortBox.Text = (_optHttpPort ?? SenderServer.DefaultHttpPort).ToString();
        var (devices, systemDefaultId) = AudioDeviceCatalog.GetRenderDevices();
        _audioDevices = devices;
        _audioDeviceCombo.Items.Clear();
        foreach (AudioDeviceInfo d in devices) _audioDeviceCombo.Items.Add(d.Name);
        if (devices.Count == 0)
        {
            _audioDeviceCombo.Items.Add("未发现可用的音频输出设备");
            _audioDeviceCombo.SelectedIndex = 0;
            _audioCheck.Checked = false;
            _audioCheck.Enabled = false;
        }
        else
        {
            string? preferredId = AudioDeviceCatalog.PickDefaultDeviceId(devices, systemDefaultId);
            int preferredIndex = devices.FindIndex(d => d.Id == preferredId);
            if (!string.IsNullOrWhiteSpace(_optAudioDevice))
            {
                int requested = devices.FindIndex(d =>
                    d.Name.Contains(_optAudioDevice, StringComparison.OrdinalIgnoreCase));
                if (requested >= 0) preferredIndex = requested;
            }
            _audioDeviceCombo.SelectedIndex = Math.Max(0, preferredIndex);
        }
        _initializing = false;
        ApplyTestPatternControlState();
        UpdateSettingsUi();
    }

    private void ApplyTestPatternControlState()
    {
        if (_testCheck.Checked)
        {
            _outputCombo.SelectedIndex = 0;
            _fpsCombo.SelectedIndex = 0;
        }
        bool canEdit = _userSettingsEnabled;
        _outputCombo.Enabled = canEdit && !_testCheck.Checked;
        _fpsCombo.Enabled = canEdit && !_testCheck.Checked;
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_initializing) return;
        if (ReferenceEquals(sender, _testCheck))
        {
            bool was = _initializing;
            _initializing = true;
            ApplyTestPatternControlState();
            _initializing = was;
        }
        UpdateSettingsUi();
        if (_server != null && _server.IsRunning && _uiSessions.Count == 0)
            VirtualDisplayManager.Remove();
    }

    private void UpdateSettingsUi()
    {
        if (_initializing) return;
        _currentSettings = ReadSettings();
        Point native = _currentSettings.VirtualDisplay is { } vd
            ? new Point(vd.EffectiveWidth, vd.EffectiveHeight)
            : StreamPlanner.GetNativeDesktopSize();
        _displayLabel.Text = _currentSettings.VirtualDisplay != null
            ? $"外置虚拟显示器 · {native.X}×{native.Y}"
            : $"主显示器 · {native.X}×{native.Y}";
        string desktopLabel = _currentSettings.VirtualDisplay != null ? "虚拟桌面" : "当前桌面";
        _encoderBadge.Text = _isAmd ? "硬件加速 · AMD AMF" : "软件编码 · 未检测到 AMD AMF";
        int fps = _currentSettings.Fps;
        if (_currentSettings.TestPattern)
        {
            _scaleHint.Text = "4K60 测试图卡 · 合成 3840×2160@60 动态画面，不采集桌面（仍发送系统声音）";
        }
        else
        {
            _scaleHint.Text = _currentSettings.Output switch
            {
                OutputMode.Native =>
                    $"原始像素 {native.X}×{native.Y}@{fps} · 不缩放、不补边，电视端保持宽高比",
                OutputMode.Qhd1440p =>
                    $"2K · 2560×1440@{fps} · 由{desktopLabel} {native.X}×{native.Y} 等比缩放并补边",
                OutputMode.FullHd1080p =>
                    $"1080p · 1920×1080@{fps} · 由{desktopLabel} {native.X}×{native.Y} 等比缩放并补边",
                _ when native.X == 3840 && native.Y == 2160 =>
                    $"原生 4K UHD · 3840×2160@{fps} · 不缩放",
                _ =>
                    $"4K UHD · 3840×2160@{fps} · {desktopLabel} {native.X}×{native.Y} 将等比上采样并补边；真 4K 需把 Windows 桌面设为 3840×2160"
            };
        }
    }

    internal static bool TryParseVirtualDisplay(string text, out int width, out int height, out int hz)
    {
        width = height = 0;
        hz = 60;
        var m = System.Text.RegularExpressions.Regex.Match(text.Trim(),
            @"^(\d{3,4})\s*[xX×]\s*(\d{3,4})(?:\s*@\s*(\d{2,3}))?$");
        if (!m.Success) return false;
        if (!int.TryParse(m.Groups[1].Value, out width) || !int.TryParse(m.Groups[2].Value, out height)) return false;
        if (m.Groups[3].Success && !int.TryParse(m.Groups[3].Value, out hz)) return false;
        return width >= 640 && width <= 7680 && height >= 360 && height <= 4320
                && (width & 1) == 0 && (height & 1) == 0 && hz >= 24 && hz <= 240;
    }

    internal static VirtualDisplayPlacement ParseVirtualPlacement(string? text) => text switch
    {
        "left" => VirtualDisplayPlacement.Left,
        "above" => VirtualDisplayPlacement.Above,
        "below" => VirtualDisplayPlacement.Below,
        _ => VirtualDisplayPlacement.Right
    };

    private static string PlacementLabel(VirtualDisplayPlacement placement) => placement switch
    {
        VirtualDisplayPlacement.Left => "左侧",
        VirtualDisplayPlacement.Above => "上方",
        VirtualDisplayPlacement.Below => "下方",
        _ => "右侧"
    };

    private void UpdateVirtualDisplayCheckText()
    {
        _virtualDisplayCheck.Text = $"外置虚拟显示器 {_virtualDisplayOptions.Width}×{_virtualDisplayOptions.Height}@{_virtualDisplayOptions.RefreshHz} " +
            $"{(_virtualDisplayOptions.Portrait ? "竖屏" : "横屏")} · {PlacementLabel(_virtualDisplayOptions.Placement)}";
        _virtualParamsLink.Enabled = _virtualDisplayCheck.Checked;
    }

    private void OnVirtualDisplayCheckChanged(object? sender, EventArgs e)
    {
        if (_initializing) return;
        if (_virtualDisplayCheck.Checked)
        {
            using var dlg = new VirtualDisplayDialog(_virtualDisplayOptions);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Result != null)
            {
                _virtualDisplayOptions = dlg.Result;
            }
            else
            {
                _initializing = true;
                _virtualDisplayCheck.Checked = false;
                _initializing = false;
            }
        }
        UpdateVirtualDisplayCheckText();
        UpdateSettingsUi();
        if (_server != null && _server.IsRunning && _uiSessions.Count == 0)
            VirtualDisplayManager.Remove();
    }

    private void EditVirtualDisplayOptions()
    {
        if (_initializing || !_virtualDisplayCheck.Checked) return;
        using var dlg = new VirtualDisplayDialog(_virtualDisplayOptions);
        if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Result == null) return;
        _virtualDisplayOptions = dlg.Result;
        UpdateVirtualDisplayCheckText();
        UpdateSettingsUi();
        if (_server != null && _server.IsRunning && _uiSessions.Count == 0)
            VirtualDisplayManager.Remove();
    }

    private void SetUserSettingsEnabled(bool enabled)
    {
        _userSettingsEnabled = enabled;
        _settingsBody.Enabled = enabled;
        _testCheck.Enabled = enabled;
        _outputCombo.Enabled = enabled && !_testCheck.Checked;
        _fpsCombo.Enabled = enabled && !_testCheck.Checked;
        _audioDeviceCombo.Enabled = enabled && _audioDevices.Count > 0;
        _audioCheck.Enabled = enabled && _audioDevices.Count > 0;
        bool portsEditable = enabled && _server != null && !_server.IsRunning;
        _controlPortBox.Enabled = portsEditable;
        _mediaPortBox.Enabled = portsEditable;
        _httpPortBox.Enabled = portsEditable;
        _actionHint.Text = enabled ? "设置将在下一次电视连接时生效" : "投屏进行中 · 新设置下次连接生效";
    }

    // ------------------------------------------------------------------
    // UI construction
    // ------------------------------------------------------------------

    private void BuildUi()
    {
        SuspendLayout();
        Text = "TVShow · 局域网 4K60 投屏";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1180, 900);
        MinimumSize = new Size(1040, 840);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = UiTheme.Bg;
        ForeColor = UiTheme.Text;
        Font = UiTheme.Ui(9.5f);
        DoubleBuffered = true;
        KeyPreview = true;
        Padding = new Padding(0);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = UiTheme.Bg,
            Margin = new Padding(0),
            Padding = new Padding(0)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);
        root.Controls.Add(BuildContent(), 0, 1);
        root.Controls.Add(BuildFooter(), 0, 2);
        ResumeLayout(true);
    }

    private Control BuildHeader()
    {
        var header = new HeaderPanel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        var logo = new LogoBadge { Location = new Point(26, 19) };
        var title = ControlFactory.Label("TVShow", UiTheme.Brand(22f, FontStyle.Bold), UiTheme.Text);
        title.BackColor = Color.Transparent;
        title.Location = new Point(90, 10);
        var subtitle = ControlFactory.Label("局域网 4K60 投屏 · 系统数字音频", UiTheme.Ui(9.5f), UiTheme.Muted);
        subtitle.BackColor = Color.Transparent;
        subtitle.Location = new Point(92, 49);
        _statusChip = new StatusChip();
        _statusChip.SetStatus("等待电视连接", ChipKind.Waiting);
        header.Controls.Add(logo);
        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(_statusChip);
        header.Resize += (_, _) =>
        {
            _statusChip.Location = new Point(Math.Max(20, header.ClientSize.Width - _statusChip.Width - 28), 23);
        };
        header.HandleCreated += (_, _) =>
        {
            _statusChip.Location = new Point(Math.Max(20, header.ClientSize.Width - _statusChip.Width - 28), 23);
        };
        return header;
    }

    private Control BuildContent()
    {
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Bg,
            Padding = new Padding(24, 16, 24, 8),
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57F));
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43F));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var left = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Bg,
            ColumnCount = 1,
            RowCount = 3,
            Margin = new Padding(0, 0, 16, 0)
        };
        left.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 470F));
        left.RowStyles.Add(new RowStyle(SizeType.Absolute, 54F));
        left.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        left.Controls.Add(BuildSettingsCard(), 0, 0);
        left.Controls.Add(BuildActionsPanel(), 0, 1);
        left.Controls.Add(BuildLogCard(), 0, 2);

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Bg,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0)
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 284F));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        right.Controls.Add(BuildInstallCard(), 0, 0);
        right.Controls.Add(BuildLiveCard(), 0, 1);

        content.Controls.Add(left, 0, 0);
        content.Controls.Add(right, 1, 0);
        return content;
    }

    private RoundedPanel BuildSettingsCard()
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(20, 15, 20, 12)
        };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            ColumnCount = 1,
            RowCount = 7,
            Margin = new Padding(0)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (int i = 0; i < 7; i++) body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _settingsBody = body;

        // Heading
        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 2)
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var headingLabel = ControlFactory.Label("共享设置", UiTheme.Ui(13.5f, FontStyle.Bold), UiTheme.Text);
        headingLabel.BackColor = UiTheme.Card;
        _encoderBadge = ControlFactory.Label("", UiTheme.Ui(8.6f), UiTheme.Accent);
        _encoderBadge.BackColor = UiTheme.Card;
        _encoderBadge.Anchor = AnchorStyles.Right;
        _encoderBadge.TextAlign = ContentAlignment.MiddleRight;
        heading.Controls.Add(headingLabel, 0, 0);
        heading.Controls.Add(_encoderBadge, 1, 0);

        // Display row
        var displayRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 6)
        };
        var displayCaption = ControlFactory.Label("当前显示器", UiTheme.Ui(8.6f), UiTheme.Muted);
        displayCaption.BackColor = UiTheme.Card;
        _displayLabel = ControlFactory.Label("主显示器", UiTheme.Ui(10f, FontStyle.Bold), UiTheme.Text);
        _displayLabel.BackColor = UiTheme.Card;
        displayRow.Controls.Add(displayCaption, 0, 0);
        displayRow.Controls.Add(_displayLabel, 0, 1);

        // Output / FPS / codec
        _outputCombo = new DarkComboBox();
        _outputCombo.Items.AddRange(new object[]
        {
            "4K UHD · 3840×2160", "原始分辨率 · 不缩放", "2K · 2560×1440", "1080p · 1920×1080"
        });
        _fpsCombo = new DarkComboBox();
        _fpsCombo.Items.AddRange(new object[] { "60 fps", "30 fps" });
        _codecCombo = new DarkComboBox();
        _codecCombo.Items.AddRange(new object[] { "自动（4K 推荐 HEVC）", "H.264（兼容优先）", "HEVC（4K60 高效）" });
        _bitrateCombo = new DarkComboBox();
        _bitrateCombo.Items.AddRange(new object[]
        {
            "20 Mbps · 轻量", "30 Mbps", "40 Mbps · 推荐", "60 Mbps · 高画质", "80 Mbps · 极清"
        });
        _audioDeviceCombo = new DarkComboBox();

        var fields = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 4)
        };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18F));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40F));
        fields.Controls.Add(BuildField("输出画质", _outputCombo, new Padding(0, 0, 8, 0)), 0, 0);
        fields.Controls.Add(BuildField("帧率", _fpsCombo, new Padding(0, 0, 8, 0)), 1, 0);
        fields.Controls.Add(BuildField("视频编码", _codecCombo, new Padding(0)), 2, 0);

        // Hint + test pattern toggle
        var hintRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 6)
        };
        hintRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        hintRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _scaleHint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 34,
            Font = UiTheme.Ui(8.5f),
            ForeColor = UiTheme.Accent,
            BackColor = UiTheme.Card,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false
        };
        _testCheck = StyleCheckBox("4K60 测试图卡");
        _testCheck.Anchor = AnchorStyles.Right;
        _testCheck.Margin = new Padding(8, 2, 0, 0);
        _toolTip.SetToolTip(_testCheck, "调试：用合成的 3840×2160@60 动态测试图卡验证 4K60 解码与带宽，不采集桌面。");
        hintRow.Controls.Add(_scaleHint, 0, 0);
        hintRow.Controls.Add(_testCheck, 1, 0);

        // Bitrate + checkboxes
        var options = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0)
        };
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36F));
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64F));
        options.Controls.Add(BuildField("视频码率", _bitrateCombo, new Padding(0, 0, 8, 0)), 0, 0);

        var checks = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = UiTheme.Card,
            Margin = new Padding(4, 15, 0, 0)
        };
        _audioCheck = StyleCheckBox("传输系统声音（48 kHz 立体声数字 PCM）");
        _mouseCheck = StyleCheckBox("捕获鼠标指针");
        _lowLatencyCheck = StyleCheckBox("极低延迟视频优先（会牺牲音画同步）");
        _inputCheck = StyleCheckBox("允许电视遥控器 / 键鼠 / 触摸屏控制电脑");
        _virtualDisplayCheck = StyleCheckBox("外置虚拟显示器");
        _virtualParamsLink = new LinkLabel
        {
            AutoSize = true,
            Text = "参数…",
            Font = UiTheme.Ui(9f),
            LinkColor = UiTheme.Accent,
            ActiveLinkColor = UiTheme.Accent,
            VisitedLinkColor = UiTheme.Accent,
            LinkBehavior = LinkBehavior.HoverUnderline,
            BackColor = UiTheme.Card,
            Margin = new Padding(6, 1, 0, 0),
            TabStop = false
        };
        _audioCheck.Margin = new Padding(0, 0, 0, 8);
        _mouseCheck.Margin = new Padding(0, 0, 0, 8);
        _lowLatencyCheck.Margin = new Padding(0, 0, 0, 8);
        _inputCheck.Margin = new Padding(0, 0, 0, 8);
        _virtualDisplayCheck.Margin = new Padding(0, 0, 0, 0);
        _toolTip.SetToolTip(_audioCheck, "通过 Windows 回环采集所选播放设备的系统声音，作为无损 PCM 与画面同步发送到电视。");
        _toolTip.SetToolTip(_audioDeviceCombo, "选择实际正在播放声音的扬声器或 HDMI 输出设备。Windows 的“数字输出/光纤输出”可能没有可回环的声音。");
        _toolTip.SetToolTip(_mouseCheck, "把鼠标指针绘制进桌面捕获画面。");
        _toolTip.SetToolTip(_lowLatencyCheck, "默认关闭：视频按音频播放进度调度，声音与画面保持同步，延迟由音频输出路径决定。勾选后视频解码完立即显示、不等音频时钟，画面延迟可压到约 10–40 ms，但声音会落后画面约 50–150 ms，音画不同步。");
        _toolTip.SetToolTip(_inputCheck, "默认关闭。开启后，连接这台电脑的电视/平板可以把遥控器方向键当鼠标、确认键当左键、返回键当右键、长按确认或菜单显示 HUD、长按返回退出；电视上的物理/蓝牙键盘、鼠标以及平板触摸也会注入到当前 Windows 前台窗口。仅应在可信局域网使用。");
        _toolTip.SetToolTip(_virtualDisplayCheck, "勾选后，连接时在 Windows 创建一个外置虚拟显示器（扩展桌面）并投屏该屏幕；分辨率、刷新率、横竖屏和相对主屏的位置由“参数…”设置。需要已安装 Parsec Virtual Display Driver。共享停止或退出时自动移除虚拟屏。");
        _toolTip.SetToolTip(_virtualParamsLink, "设置外置虚拟显示器的分辨率、刷新率、横屏/竖屏以及放在主显示器的哪一侧。");
        checks.Controls.Add(_audioCheck, 0, 0);
        checks.Controls.Add(_mouseCheck, 0, 1);
        checks.Controls.Add(_lowLatencyCheck, 0, 2);
        checks.Controls.Add(_inputCheck, 0, 3);
        var virtualRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0)
        };
        virtualRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        virtualRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        virtualRow.Controls.Add(_virtualDisplayCheck, 0, 0);
        virtualRow.Controls.Add(_virtualParamsLink, 1, 0);
        checks.Controls.Add(virtualRow, 0, 4);
        options.Controls.Add(checks, 1, 0);

        var audioSourceRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 2)
        };
        audioSourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        audioSourceRow.Controls.Add(BuildField("系统声音来源 · WASAPI 回环（选择正在发声的播放设备）", _audioDeviceCombo, new Padding(0)), 0, 0);

        // Service ports (TCP). Discovery stays on well-known UDP 47801 so
        // receivers can find this PC, then the discovery reply advertises the
        // custom control port and SESSION advertises media/HTTPS ports.
        _controlPortBox = MakePortBox();
        _mediaPortBox = MakePortBox();
        _httpPortBox = MakePortBox();
        var portRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 4, 0, 2)
        };
        portRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72F));
        portRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.4F));
        portRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3F));
        portRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3F));
        var portCaption = ControlFactory.Label("服务端口", UiTheme.Ui(8.6f), UiTheme.Muted);
        portCaption.BackColor = UiTheme.Card;
        portCaption.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        portCaption.Margin = new Padding(0, 0, 4, 9);
        portRow.Controls.Add(portCaption, 0, 0);
        portRow.Controls.Add(BuildField("控制 TCP", _controlPortBox, new Padding(0, 0, 10, 0)), 1, 0);
        portRow.Controls.Add(BuildField("媒体 TCP", _mediaPortBox, new Padding(0, 0, 10, 0)), 2, 0);
        portRow.Controls.Add(BuildField("HTTPS / OTA TCP", _httpPortBox, new Padding(0)), 3, 0);
        _toolTip.SetToolTip(_controlPortBox, "电视/平板发现电脑后连接的控制端口（默认 47800）。停止共享后可修改；发现广播固定 UDP 47801。");
        _toolTip.SetToolTip(_mediaPortBox, "投屏媒体流端口（默认 47801）。停止共享后可修改；接收端会从会话信息自动获取。");
        _toolTip.SetToolTip(_httpPortBox, "接收端 APK 下载与 OTA 的 HTTPS 端口（默认 47890）。停止共享后可修改。");

        body.Controls.Add(heading, 0, 0);
        body.Controls.Add(displayRow, 0, 1);
        body.Controls.Add(fields, 0, 2);
        body.Controls.Add(audioSourceRow, 0, 3);
        body.Controls.Add(portRow, 0, 4);
        body.Controls.Add(hintRow, 0, 5);
        body.Controls.Add(options, 0, 6);
        card.Controls.Add(body);

        _outputCombo.SelectedIndexChanged += OnSettingsChanged;
        _fpsCombo.SelectedIndexChanged += OnSettingsChanged;
        _codecCombo.SelectedIndexChanged += OnSettingsChanged;
        _bitrateCombo.SelectedIndexChanged += OnSettingsChanged;
        _audioDeviceCombo.SelectedIndexChanged += OnSettingsChanged;
        _audioCheck.CheckedChanged += OnSettingsChanged;
        _mouseCheck.CheckedChanged += OnSettingsChanged;
        _lowLatencyCheck.CheckedChanged += OnSettingsChanged;
        _inputCheck.CheckedChanged += OnSettingsChanged;
        _virtualDisplayCheck.CheckedChanged += OnVirtualDisplayCheckChanged;
        _virtualParamsLink.LinkClicked += (_, _) => EditVirtualDisplayOptions();
        _testCheck.CheckedChanged += OnSettingsChanged;
        return card;
    }

    private static TextBox MakePortBox()
    {
        return new TextBox
        {
            MaxLength = 5,
            TextAlign = HorizontalAlignment.Center,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Color.FromArgb(9, 17, 30),
            ForeColor = UiTheme.Text,
            Font = UiTheme.Mono(9.5f)
        };
    }

    private static Control BuildField(string label, Control input, Padding margin)
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Card,
            Margin = margin,
            Padding = new Padding(0)
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var caption = ControlFactory.Label(label, UiTheme.Ui(8.6f), UiTheme.Muted);
        caption.BackColor = UiTheme.Card;
        caption.Margin = new Padding(0, 0, 0, 4);
        input.Dock = DockStyle.Fill;
        input.Margin = new Padding(0);
        panel.Controls.Add(caption, 0, 0);
        panel.Controls.Add(input, 0, 1);
        return panel;
    }

    private static CheckBox StyleCheckBox(string text)
    {
        return new CheckBox
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = UiTheme.Card,
            ForeColor = UiTheme.Text,
            Font = UiTheme.Ui(9.2f),
            UseVisualStyleBackColor = false,
            UseMnemonic = false,
            Cursor = Cursors.Hand
        };
    }

    private Control BuildActionsPanel()
    {
        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Bg,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0)
        };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        _shareButton = ControlFactory.FlatButton("停止共享", primary: true);
        _shareButton.Width = 170;
        _shareButton.Margin = new Padding(0, 0, 10, 8);
        _shareButton.Click += async (_, _) =>
        {
            if (_startingOrStopping || _closing) return;
            if (_server.IsRunning) await StopSharingAsync();
            else await StartSharingAsync();
        };
        _copyButton = ControlFactory.FlatButton("复制安装地址");
        _copyButton.Width = 154;
        _copyButton.Font = UiTheme.Ui(9.5f, FontStyle.Bold);
        _copyButton.Margin = new Padding(0, 0, 12, 8);
        _copyButton.Click += (_, _) => CopyInstallUrl();
        _actionHint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            Font = UiTheme.Ui(8.6f),
            ForeColor = UiTheme.Faint,
            BackColor = UiTheme.Bg,
            Margin = new Padding(0, 0, 0, 8),
            UseMnemonic = false,
            Text = "设置将在下一次电视连接时生效"
        };
        actions.Controls.Add(_shareButton, 0, 0);
        actions.Controls.Add(_copyButton, 1, 0);
        actions.Controls.Add(_actionHint, 2, 0);
        return actions;
    }

    private RoundedPanel BuildLogCard()
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(18, 12, 18, 14)
        };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28F));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0)
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = ControlFactory.Label("运行日志", UiTheme.Ui(12.5f, FontStyle.Bold), UiTheme.Text);
        title.BackColor = UiTheme.Card;
        var live = ControlFactory.Label("实时诊断", UiTheme.Ui(8.3f), UiTheme.Faint);
        live.BackColor = UiTheme.Card;
        live.Anchor = AnchorStyles.Right;
        heading.Controls.Add(title, 0, 0);
        heading.Controls.Add(live, 1, 0);
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(9, 17, 30),
            ForeColor = Color.FromArgb(181, 198, 220),
            Font = UiTheme.Mono(8.6f),
            ScrollBars = ScrollBars.Vertical,
            WordWrap = false,
            TabStop = false,
            Margin = new Padding(0),
            ShortcutsEnabled = true
        };
        grid.Controls.Add(heading, 0, 0);
        grid.Controls.Add(_logBox, 0, 1);
        card.Controls.Add(grid);
        return card;
    }

    private RoundedPanel BuildInstallCard()
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 10),
            Padding = new Padding(20, 15, 20, 12)
        };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            ColumnCount = 1,
            RowCount = 5,
            Margin = new Padding(0)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 4)
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = ControlFactory.Label("安卓 TV / 平板安装", UiTheme.Ui(13f, FontStyle.Bold), UiTheme.Text);
        title.BackColor = UiTheme.Card;
        var chip = ControlFactory.Label("APK · v1.0.0", UiTheme.Ui(8.3f), UiTheme.Accent);
        chip.BackColor = UiTheme.Card;
        chip.Anchor = AnchorStyles.Right;
        heading.Controls.Add(title, 0, 0);
        heading.Controls.Add(chip, 1, 0);

        var desc = new Label
        {
            Dock = DockStyle.Fill,
            Height = 46,
            AutoSize = false,
            Text = "在电视或平板浏览器打开以下 HTTPS 地址（首次需选择“高级 → 继续访问”自签证书），下载并安装接收端：",
            ForeColor = UiTheme.Muted,
            BackColor = UiTheme.Card,
            Font = UiTheme.Ui(9.1f),
            Margin = new Padding(0, 0, 0, 4),
            UseMnemonic = false
        };

        var urlPanel = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Height = 38,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(11, 6, 11, 5),
            Radius = 10,
            FillColor = UiTheme.Field,
            BorderColor = UiTheme.InputBorder,
            BackColor = UiTheme.Field
        };
        _urlBox = new TextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = UiTheme.Field,
            ForeColor = UiTheme.Accent,
            Font = UiTheme.Mono(9.6f),
            Text = "正在获取地址…",
            TabStop = false,
            Cursor = Cursors.Hand
        };
        _urlBox.Click += (_, _) => CopyInstallUrl();
        urlPanel.Controls.Add(_urlBox);

        var steps = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Height = 66,
            Text = "① 安装并启动 TVShow 接收端\n② 在上方选择这台电脑，自动全屏播放\n③ 支持触摸与电视遥控器，按返回键退出",
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Card,
            Font = UiTheme.Ui(9.1f),
            Margin = new Padding(0, 0, 0, 4),
            UseMnemonic = false
        };
        var footer = ControlFactory.Label("也可用 adb install tvshow-receiver.apk 安装", UiTheme.Ui(8.2f), UiTheme.Faint);
        footer.BackColor = UiTheme.Card;
        footer.Margin = new Padding(0);

        body.Controls.Add(heading, 0, 0);
        body.Controls.Add(desc, 0, 1);
        body.Controls.Add(urlPanel, 0, 2);
        body.Controls.Add(steps, 0, 3);
        body.Controls.Add(footer, 0, 4);
        card.Controls.Add(body);
        return card;
    }

    private RoundedPanel BuildLiveCard()
    {
        var card = new RoundedPanel
        {
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(20, 15, 20, 14)
        };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = UiTheme.Card,
            ColumnCount = 1,
            RowCount = 5,
            Margin = new Padding(0)
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        var title = ControlFactory.Label("实时状态", UiTheme.Ui(13f, FontStyle.Bold), UiTheme.Text);
        title.BackColor = UiTheme.Card;
        title.Margin = new Padding(0, 0, 0, 8);

        var statePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 8)
        };
        _liveHeadline = ControlFactory.Label("等待电视连接", UiTheme.Ui(16.5f, FontStyle.Bold), UiTheme.Text);
        _liveHeadline.BackColor = UiTheme.Card;
        _liveSub = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 54,
            Text = "在电视端启动 TVShow，接收端会自动发现这台电脑。",
            Font = UiTheme.Ui(9.1f),
            ForeColor = UiTheme.Muted,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 4, 0, 0),
            UseMnemonic = false
        };
        statePanel.Controls.Add(_liveHeadline, 0, 0);
        statePanel.Controls.Add(_liveSub, 0, 1);

        var metrics = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 8)
        };
        for (int c = 0; c < 3; c++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
        metrics.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
        metrics.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
        AddMetric(metrics, "解码帧率", "— fps", 0, 0);
        AddMetric(metrics, "实时码率", "— Mbps", 1, 0);
        AddMetric(metrics, "丢帧", "—", 2, 0);
        AddMetric(metrics, "视频格式", "—", 0, 1);
        AddMetric(metrics, "数字音频", "—", 1, 1);
        AddMetric(metrics, "电视端", "—", 2, 1);

        var throughput = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 4)
        };
        var throughputHeader = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 0, 0, 4)
        };
        throughputHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        throughputHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var thLabel = ControlFactory.Label("链路吞吐", UiTheme.Ui(8.7f), UiTheme.Muted);
        thLabel.BackColor = UiTheme.Card;
        _throughputText = ControlFactory.Label("— / — Mbps", UiTheme.Ui(8.7f), UiTheme.Muted);
        _throughputText.BackColor = UiTheme.Card;
        _throughputText.Anchor = AnchorStyles.Right;
        throughputHeader.Controls.Add(thLabel, 0, 0);
        throughputHeader.Controls.Add(_throughputText, 1, 0);
        _throughputBar = new ThroughputBar { Dock = DockStyle.Fill, Height = 18, Margin = new Padding(0, 0, 0, 6) };
        throughput.Controls.Add(throughputHeader, 0, 0);
        throughput.Controls.Add(_throughputBar, 0, 1);

        var footer = new Label
        {
            Dock = DockStyle.Fill,
            Text = "TLS 加密媒体/控制 · AES-256-GCM 加密发现 · HTTPS APK · 最多 4 台设备同时接入\n每台设备使用独立编码与音频会话；内嵌自签证书用于链路加密，不是账号级身份认证。",
            Font = UiTheme.Ui(8.3f),
            ForeColor = UiTheme.Faint,
            BackColor = UiTheme.Card,
            TextAlign = ContentAlignment.BottomLeft,
            AutoSize = false,
            Margin = new Padding(0)
        };

        body.Controls.Add(title, 0, 0);
        body.Controls.Add(statePanel, 0, 1);
        body.Controls.Add(metrics, 0, 2);
        body.Controls.Add(throughput, 0, 3);
        body.Controls.Add(footer, 0, 4);
        card.Controls.Add(body);
        return card;
    }

    private void AddMetric(TableLayoutPanel grid, string caption, string initial, int column, int row)
    {
        var cell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = UiTheme.Card,
            Margin = new Padding(0, 2, 8, 4)
        };
        cell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        cell.RowStyles.Add(new RowStyle(SizeType.Absolute, 27F));
        cell.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var value = new Label
        {
            Dock = DockStyle.Fill,
            Text = initial,
            Font = UiTheme.Ui(14.5f, FontStyle.Bold),
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Card,
            AutoSize = false,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0),
            UseMnemonic = false
        };
        var cap = ControlFactory.Label(caption, UiTheme.Ui(8.3f), UiTheme.Faint);
        cap.BackColor = UiTheme.Card;
        cap.Dock = DockStyle.Fill;
        cap.AutoSize = false;
        cap.TextAlign = ContentAlignment.MiddleLeft;
        cap.Margin = new Padding(0);
        cell.Controls.Add(value, 0, 0);
        cell.Controls.Add(cap, 0, 1);
        grid.Controls.Add(cell, column, row);
        switch (caption)
        {
            case "解码帧率": _metricFps = value; break;
            case "实时码率": _metricMbps = value; break;
            case "丢帧": _metricDrops = value; break;
            case "视频格式": _metricVideo = value; break;
            case "数字音频": _metricAudio = value; break;
            case "电视端": _metricClient = value; break;
        }
    }

    private Control BuildFooter()
    {
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(6, 10, 19),
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(26, 0, 26, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var left = ControlFactory.Label("仅限可信局域网 · TLS 控制/媒体/HTTPS · AES-256-GCM 发现 · 服务端口可自定义 · 发现固定 UDP 47801",
            UiTheme.Ui(8.1f), UiTheme.Faint);
        left.BackColor = Color.FromArgb(6, 10, 19);
        left.Anchor = AnchorStyles.Left;
        left.TextAlign = ContentAlignment.MiddleLeft;
        var right = ControlFactory.Label("TVShow v1.0.0", UiTheme.Ui(8.1f), UiTheme.Faint);
        right.BackColor = Color.FromArgb(6, 10, 19);
        right.Anchor = AnchorStyles.Right;
        right.TextAlign = ContentAlignment.MiddleRight;
        footer.Controls.Add(left, 0, 0);
        footer.Controls.Add(right, 1, 0);
        return footer;
    }

    // ------------------------------------------------------------------
    // Runtime state and server events
    // ------------------------------------------------------------------

    private bool TryReadPorts(out int controlPort, out int mediaPort, out int httpPort, out string error)
    {
        controlPort = mediaPort = httpPort = 0;
        error = "";
        if (!int.TryParse(_controlPortBox.Text.Trim(), out controlPort) || controlPort < 1 || controlPort > 65535)
        {
            error = "控制端口必须是 1–65535 的数字";
            return false;
        }
        if (!int.TryParse(_mediaPortBox.Text.Trim(), out mediaPort) || mediaPort < 1 || mediaPort > 65535)
        {
            error = "媒体端口必须是 1–65535 的数字";
            return false;
        }
        if (!int.TryParse(_httpPortBox.Text.Trim(), out httpPort) || httpPort < 1 || httpPort > 65535)
        {
            error = "HTTPS/OTA 端口必须是 1–65535 的数字";
            return false;
        }
        if (controlPort == mediaPort || controlPort == httpPort || mediaPort == httpPort)
        {
            error = "控制、媒体、HTTPS 三个端口不能相同";
            return false;
        }
        return true;
    }

    private bool ApplyPortsFromUi(bool logError)
    {
        if (!TryReadPorts(out int c, out int m, out int h, out string error))
        {
            if (logError) AppendLog("端口设置无效：" + error);
            return false;
        }
        try
        {
            _server.ConfigurePorts(c, m, h);
            return true;
        }
        catch (Exception ex)
        {
            if (logError) AppendLog("端口配置失败：" + ex.Message);
            return false;
        }
    }

    private async Task OnShownAsync()
    {
        ApplyPortsFromUi(false);
        _urlBox.Text = _server.InstallUrl;
        AppendLog($"TVShow Sender 1.0.0 · 本机 {Environment.MachineName} · {NetworkUtil.GetPrimaryIPv4()}");
        AppendLog($"显卡：{(_gpuNames.Length == 0 ? "未识别" : _gpuNames)}");
        AppendLog($"编码器：{(_isAmd ? "AMD AMF 硬件编码（H.264 / HEVC）" : "FFmpeg 软件编码（libx264 / libx265）")}");
        AppendLog($"FFmpeg：{_ffmpegPath} {(_ffmpegPath.Length > 0 && File.Exists(_ffmpegPath) ? "✓" : "（未找到，请把 ffmpeg.exe 放到程序目录）")}");
        AppendLog($"接收端 APK：{_apkPath} {(File.Exists(_apkPath) ? "✓" : "（未找到）")}");
        AppendLog("电视端安装地址：" + _server.InstallUrl);
        if (_optNoStart)
        {
            SetStoppedUi(initial: true);
        }
        else
        {
            await StartSharingAsync();
        }
    }

    private async Task StartSharingAsync()
    {
        if (_startingOrStopping || _closing || _server.IsRunning) return;
        _startingOrStopping = true;
        _shareButton.Enabled = false;
        try
        {
            if (!ApplyPortsFromUi(true))
                throw new InvalidOperationException("端口设置无效，请检查“服务端口”（1–65535 且互不相同）");
            _urlBox.Text = _server.InstallUrl;
            await _server.StartAsync();
            if (_closing || IsDisposed) return;
            _uiSessions.Clear();
            _endedTokens.Clear();
            _shareButton.Text = "停止共享";
            _statusChip.SetStatus("等待电视连接", ChipKind.Waiting);
            _liveHeadline.Text = "等待电视连接";
            _liveSub.Text = "在电视端启动 TVShow，接收端会自动发现这台电脑。";
            SetUserSettingsEnabled(true);
            ResetMetrics();
            AppendLog("共享已开启，等待电视端连接。");
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _statusChip.SetStatus("共享启动失败", ChipKind.Error);
            _liveHeadline.Text = "共享启动失败";
            _liveSub.Text = ex.Message;
            AppendLog("启动共享失败：" + ex.Message);
            _shareButton.Text = "开始共享";
        }
        finally
        {
            _startingOrStopping = false;
            if (!IsDisposed)
            {
                _shareButton.Enabled = true;
                _shareButton.Text = _server.IsRunning ? "停止共享" : "开始共享";
            }
        }
    }

    private async Task StopSharingAsync()
    {
        if (_startingOrStopping || _closing) return;
        _startingOrStopping = true;
        _shareButton.Enabled = false;
        try
        {
            await _server.StopAsync();
            VirtualDisplayManager.Remove();
            if (_closing || IsDisposed) return;
            _uiSessions.Clear();
            _endedTokens.Clear();
            SetStoppedUi(initial: false);
            AppendLog("共享已停止。");
        }
        finally
        {
            _startingOrStopping = false;
            if (!IsDisposed)
            {
                _shareButton.Enabled = true;
                _shareButton.Text = _server.IsRunning ? "停止共享" : "开始共享";
            }
        }
    }

    private void SetStoppedUi(bool initial)
    {
        _statusChip.SetStatus("共享已停止", ChipKind.Stopped);
        _liveHeadline.Text = "共享已停止";
        _liveSub.Text = "点击左侧“开始共享”后，电视端将重新发现这台电脑。";
        _shareButton.Text = "开始共享";
        _uiSessions.Clear();
        _endedTokens.Clear();
        SetUserSettingsEnabled(true);
        ResetMetrics();
        if (!initial) _urlBox.Text = _server.InstallUrl;
    }

    private void HandlePending(SessionInfo info)
    {
        if (_closing || !_server.IsRunning || _endedTokens.Contains(info.Token)) return;
        if (_uiSessions.TryGetValue(info.Token, out SessionUiState? existing))
        {
            if (existing.Started) return;
            existing.Info = info;
        }
        else
        {
            _uiSessions[info.Token] = new SessionUiState(info);
            AppendLog($"正在连接 {info.ReceiverDevice} · {info.Width}×{info.Height}@{info.Fps} {info.CodecLabel}");
        }
        RefreshSessionUi();
    }

    private void HandleStreamingStarted(SessionInfo info)
    {
        if (_closing || !_server.IsRunning || _endedTokens.Contains(info.Token)) return;
        if (!_uiSessions.TryGetValue(info.Token, out SessionUiState? state))
        {
            state = new SessionUiState(info);
            _uiSessions[info.Token] = state;
        }
        state.Info = info;
        if (!state.Started)
        {
            state.Started = true;
            AppendLog($"开始投屏到 {info.ReceiverDevice} · {info.Width}×{info.Height}@{info.Fps} {info.CodecLabel}");
        }
        RefreshSessionUi();
    }

    private void HandleStats(ReceiverStats stats)
    {
        if (_closing || !_server.IsRunning || string.IsNullOrEmpty(stats.SessionToken)) return;
        if (!_uiSessions.TryGetValue(stats.SessionToken, out SessionUiState? state)) return;
        state.Stats = stats;
        RefreshSessionUi();
    }

    private void HandleSessionEnded(SessionInfo info, string reason)
    {
        if (_closing) return;
        if (!_endedTokens.Add(info.Token)) return;
        bool existed = _uiSessions.Remove(info.Token);
        if (!_server.IsRunning) return;
        if (existed) AppendLog($"设备 {info.ReceiverDevice} 已结束：{reason}");
        if (_uiSessions.Count == 0)
        {
            SetUserSettingsEnabled(true);
            ResetMetrics();
            _statusChip.SetStatus("等待电视连接", ChipKind.Waiting);
            _liveHeadline.Text = "等待电视连接";
            _liveSub.Text = "在电视端启动 TVShow，接收端会自动发现这台电脑。";
            _actionHint.Text = "设置将在下一次电视连接时生效";
        }
        else
        {
            RefreshSessionUi();
        }
    }

    private void RefreshSessionUi()
    {
        if (_closing) return;
        int total = _uiSessions.Count;
        if (total == 0)
        {
            ResetMetrics();
            return;
        }
        List<SessionUiState> states = _uiSessions.Values.ToList();
        bool anyStarted = states.Any(s => s.Started);
        int startedCount = states.Count(s => s.Started);
        if (_userSettingsEnabled) SetUserSettingsEnabled(false);

        if (anyStarted)
        {
            _statusChip.SetStatus(total == 1 ? "正在投屏" : $"正在投屏 · {total} 台", ChipKind.Streaming);
            _liveHeadline.Text = total == 1
                ? $"正在投屏到 {states[0].Info.ReceiverDevice}"
                : $"正在投屏到 {total} 台设备";
        }
        else
        {
            _statusChip.SetStatus(total == 1 ? "正在连接电视…" : $"正在连接 {total} 台设备…", ChipKind.Pending);
            _liveHeadline.Text = total == 1
                ? $"正在连接 {states[0].Info.ReceiverDevice}"
                : $"正在连接 {total} 台设备";
        }

        var subLines = new List<string>();
        foreach (SessionUiState state in states)
        {
            if (state.Started && state.Stats != null)
            {
                ReceiverStats s = state.Stats;
                string lat = s.LatencyMs > 0 ? $"{s.LatencyMs:0} ms" : "—";
                subLines.Add($"{state.Info.ReceiverDevice} · {s.Fps:0.0} fps · 延迟 {lat}");
            }
            else if (state.Started)
            {
                subLines.Add($"{state.Info.ReceiverDevice} · 已连接，等待统计…");
            }
            else
            {
                subLines.Add($"{state.Info.ReceiverDevice} · 正在连接…");
            }
        }
        if (subLines.Count > 3)
        {
            subLines = subLines.Take(2).ToList();
            subLines.Add($"… 另有 {total - 2} 台设备");
        }
        _liveSub.Text = string.Join(Environment.NewLine, subLines);

        double minFps = double.MaxValue;
        bool gotStats = false;
        double totalMbps = 0;
        long totalDrops = 0;
        double totalTarget = 0;
        bool anyAudio = false, anyAudioAsked = false;
        string? format = null;
        bool mixedFormat = false;
        var latencies = new List<double>();
        foreach (SessionUiState state in states)
        {
            if (state.Started) totalTarget += state.Info.Bitrate / 1_000_000.0;
            if (state.Info.Audio) anyAudioAsked = true;
            ReceiverStats? s = state.Stats;
            if (s == null) continue;
            gotStats = true;
            minFps = Math.Min(minFps, s.Fps);
            totalMbps += s.Mbps;
            totalDrops += s.Dropped;
            string sf = $"{s.Width}×{s.Height} · {s.Codec}";
            if (format == null) format = sf;
            else if (format != sf) mixedFormat = true;
            if (s.Audio) anyAudio = true;
            if (s.LatencyMs > 0) latencies.Add(s.LatencyMs);
        }
        _metricFps.Text = gotStats ? $"{minFps:0.0} fps" : "— fps";
        _metricMbps.Text = gotStats ? $"{totalMbps:0.0} Mbps" : "— Mbps";
        _metricDrops.Text = gotStats ? totalDrops.ToString("N0") : "—";
        _metricVideo.Text = format == null ? "—" : (mixedFormat ? $"混合（{total} 台）" : format);
        _metricAudio.Text = anyAudio
            ? (startedCount > 1 ? $"{startedCount} 台 · 48 kHz 立体声" : "48 kHz 立体声")
            : (gotStats ? (anyAudioAsked ? "等待音频…" : "未启用") : "—");
        _metricClient.Text = total == 1 ? states[0].Info.ReceiverDevice : $"{total} 台设备";
        _throughputBar.SetValue(totalMbps, Math.Max(1.0, totalTarget));
        string latencyText = latencies.Count > 0 ? $"{latencies.Average():0} ms" : "—";
        _throughputText.Text = $"{totalMbps:0.0} / {Math.Max(1.0, totalTarget):0} Mbps · 延迟 {latencyText}";
    }

    private void ResetMetrics()
    {
        _metricFps.Text = "— fps";
        _metricMbps.Text = "— Mbps";
        _metricDrops.Text = "—";
        _metricVideo.Text = "—";
        _metricAudio.Text = "—";
        _metricClient.Text = "—";
        _throughputBar.Reset();
        _throughputText.Text = "— / — Mbps";
    }

    private void CopyInstallUrl()
    {
        try
        {
            Clipboard.SetText(_server.InstallUrl);
            AppendLog("已复制安装地址：" + _server.InstallUrl);
        }
        catch (Exception ex)
        {
            AppendLog("复制失败：" + ex.Message);
        }
    }

    private void AppendLog(string message)
    {
        if (_closing && IsDisposed) return;
        string stamp = DateTime.Now.ToString("HH:mm:ss.fff");
        string line = $"[{stamp}] {message}";
        try
        {
            lock (_fileLock)
            {
                _logWriter?.WriteLine($"{DateTime.Now:yyyy-MM-dd} {line}");
            }
        }
        catch
        {
        }
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => AppendLog(message)); } catch { }
            return;
        }
        if (_logBox == null) return;
        _logBox.AppendText(line + Environment.NewLine);
        if (_logBox.Lines.Length > 450)
        {
            string[] lines = _logBox.Lines;
            _logBox.Text = string.Join(Environment.NewLine, lines.Skip(lines.Length - 350)) + Environment.NewLine;
        }
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed || _closing) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(action); } catch { }
        }
        else action();
    }

    private void OnFormClosingHandler(object? sender, FormClosingEventArgs e)
    {
        if (_closing) return;
        _closing = true;
        try { VirtualDisplayManager.Remove(); } catch { }
        try
        {
            // StopAsync uses awaits; running it directly on the WinForms UI
            // thread while blocking on the result deadlocks (the continuation
            // needs the very UI thread we are blocking). Run it on the
            // thread pool with a bounded wait so closing the window always
            // completes and releases the virtual display and encoder.
            Task.Run(() => _server.StopAsync()).Wait(4000);
        }
        catch
        {
        }
        try { VirtualDisplayManager.Remove(); } catch { }
        try
        {
            lock (_fileLock)
            {
                _logWriter?.Flush();
                _logWriter?.Dispose();
                _logWriter = null;
            }
        }
        catch
        {
        }
        _toolTip.Dispose();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int dark = 1;
            _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            _ = DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
        }
        catch
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
