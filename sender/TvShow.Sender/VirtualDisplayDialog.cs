namespace TvShow.Sender;

internal sealed class VirtualDisplayDialog : Form
{
    private readonly ComboBox _resolution = new();
    private readonly ComboBox _refresh = new();
    private readonly ComboBox _orientation = new();
    private readonly ComboBox _placement = new();

    public VirtualDisplayOptions? Result { get; private set; }

    public VirtualDisplayDialog(VirtualDisplayOptions current)
    {
        Text = "外置显示器参数";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        BackColor = UiTheme.Bg;
        ForeColor = UiTheme.Text;
        Font = UiTheme.Ui(10f);
        ClientSize = new Size(560, 310);

        _resolution.DropDownStyle = ComboBoxStyle.DropDownList;
        _resolution.Items.AddRange(new object[] { "1920×1080", "2560×1440", "3840×2160", "1280×720" });
        string resolutionText = $"{current.Width}×{current.Height}";
        if (!_resolution.Items.Contains(resolutionText)) _resolution.Items.Add(resolutionText);
        _resolution.Text = resolutionText;
        _refresh.DropDownStyle = ComboBoxStyle.DropDownList;
        _refresh.Items.AddRange(new object[] { "60", "144", "240" });
        if (!_refresh.Items.Contains(current.RefreshHz.ToString()))
            _refresh.Items.Add(current.RefreshHz.ToString());
        _refresh.Text = current.RefreshHz.ToString();
        _orientation.DropDownStyle = ComboBoxStyle.DropDownList;
        _orientation.Items.AddRange(new object[] { "横屏（基准分辨率）", "竖屏（旋转 90°）" });
        _orientation.SelectedIndex = current.Portrait ? 1 : 0;
        _placement.DropDownStyle = ComboBoxStyle.DropDownList;
        _placement.Items.AddRange(new object[] { "主屏右侧", "主屏左侧", "主屏上方", "主屏下方" });
        _placement.SelectedIndex = (int)current.Placement;
        foreach (ComboBox combo in new[] { _resolution, _refresh, _orientation, _placement })
        {
            combo.Font = UiTheme.Ui(10f);
            combo.BackColor = UiTheme.Card;
            combo.ForeColor = UiTheme.Text;
            combo.FlatStyle = FlatStyle.Flat;
            combo.Width = 260;
            combo.Margin = new Padding(0, 5, 0, 8);
        }

        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 6,
            Padding = new Padding(24, 18, 24, 12),
            BackColor = UiTheme.Bg
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66F));
        AddRow(body, 0, "分辨率（横向基准）", _resolution);
        AddRow(body, 1, "刷新率 Hz", _refresh);
        AddRow(body, 2, "方向", _orientation);
        AddRow(body, 3, "位置（相对主屏）", _placement);
        var hint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = 44,
            ForeColor = UiTheme.Muted,
            BackColor = UiTheme.Bg,
            Font = UiTheme.Ui(8.4f),
            Text = "例如 1920×1080@60：右侧横屏为 1920×1080，竖屏为 1080×1920。刷新率 60/144/240 Hz。\r\n虚拟显示器由 Parsec VDD 驱动创建；共享停止/退出时自动移除。"
        };
        body.Controls.Add(hint, 0, 4);
        body.SetColumnSpan(hint, 2);
        body.RowStyles.Add(new RowStyle(SizeType.Absolute, 46F));

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = UiTheme.Bg,
            Padding = new Padding(0, 5, 0, 0)
        };
        var ok = new Button { Text = "确定", Width = 96, Height = 34, BackColor = UiTheme.Card, ForeColor = UiTheme.Text, FlatStyle = FlatStyle.Flat };
        var cancel = new Button { Text = "取消", Width = 96, Height = 34, DialogResult = DialogResult.Cancel, BackColor = UiTheme.Card, ForeColor = UiTheme.Text, FlatStyle = FlatStyle.Flat };
        ok.Click += (_, _) =>
        {
            if (!MainForm.TryParseVirtualDisplay(_resolution.Text, out int w, out int h, out int hz) ||
                !int.TryParse(_refresh.Text.Trim(), out hz) || hz < 24 || hz > 240)
            {
                MessageBox.Show(this, "请输入有效分辨率（如 1920×1080）和刷新率（24–240 Hz）。", "外置显示器参数",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            hz = int.Parse(_refresh.Text.Trim());
            if (hz < 24 || hz > 240)
            {
                MessageBox.Show(this, "刷新率需在 24–240 Hz 之间。", "外置显示器参数",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Result = new VirtualDisplayOptions(w, h, hz, _orientation.SelectedIndex == 1,
                (VirtualDisplayPlacement)Math.Max(0, _placement.SelectedIndex));
            DialogResult = DialogResult.OK;
            Close();
        };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        body.Controls.Add(buttons, 0, 5);
        body.SetColumnSpan(buttons, 2);
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        Controls.Add(body);
        AcceptButton = ok;
        CancelButton = cancel;
    }

    private static void AddRow(TableLayoutPanel body, int row, string label, Control control)
    {
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.Controls.Add(new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = UiTheme.Text,
            BackColor = UiTheme.Bg,
            Margin = new Padding(0, 8, 12, 8)
        }, 0, row);
        body.Controls.Add(control, 1, row);
    }
}
