using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace TvShow.Sender;

internal static class UiTheme
{
    public static readonly Color Bg = Color.FromArgb(6, 10, 18);
    public static readonly Color HeaderStart = Color.FromArgb(12, 26, 46);
    public static readonly Color HeaderEnd = Color.FromArgb(8, 15, 27);
    public static readonly Color Card = Color.FromArgb(15, 25, 42);
    public static readonly Color CardBorder = Color.FromArgb(35, 54, 81);
    public static readonly Color Field = Color.FromArgb(9, 18, 32);
    public static readonly Color FieldFocus = Color.FromArgb(18, 36, 57);
    public static readonly Color InputBorder = Color.FromArgb(43, 65, 96);
    public static readonly Color Text = Color.FromArgb(244, 248, 255);
    public static readonly Color Muted = Color.FromArgb(152, 169, 195);
    public static readonly Color Faint = Color.FromArgb(104, 122, 148);
    public static readonly Color Accent = Color.FromArgb(43, 224, 196);
    public static readonly Color AccentInk = Color.FromArgb(5, 32, 28);
    public static readonly Color Blue = Color.FromArgb(84, 153, 255);
    public static readonly Color Green = Color.FromArgb(52, 211, 153);
    public static readonly Color Amber = Color.FromArgb(251, 191, 36);
    public static readonly Color Red = Color.FromArgb(248, 113, 113);

    public static Font F(string family, float size, FontStyle style = FontStyle.Regular) =>
        new(family, size, style, GraphicsUnit.Point);

    public static Font Ui(float size, FontStyle style = FontStyle.Regular) =>
        F("Microsoft YaHei UI", size, style);

    public static Font Brand(float size, FontStyle style = FontStyle.Bold) =>
        F("Segoe UI", size, style);

    public static Font Mono(float size, FontStyle style = FontStyle.Regular) =>
        F("Consolas", size, style);

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Max(2, radius * 2);
        if (d > bounds.Width) d = bounds.Width;
        if (d > bounds.Height) d = bounds.Height;
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class HeaderPanel : Panel
{
    public HeaderPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = UiTheme.HeaderEnd;
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var brush = new LinearGradientBrush(new Point(0, 0), new Point(Math.Max(1, Width), Height),
            UiTheme.HeaderStart, UiTheme.HeaderEnd);
        e.Graphics.FillRectangle(brush, ClientRectangle);
        using var glow = new SolidBrush(Color.FromArgb(18, 43, 224, 196));
        e.Graphics.FillEllipse(glow, Width - 360, -230, 560, 420);
        using var line = new Pen(Color.FromArgb(85, 43, 224, 196), 1.2f);
        e.Graphics.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }
}

internal sealed class LogoBadge : Control
{
    public LogoBadge()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Size = new Size(50, 50);
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.HeaderEnd);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = UiTheme.RoundedRect(rect, 14);
        using var brush = new LinearGradientBrush(new Point(0, 0), new Point(Width, Height),
            UiTheme.Accent, Color.FromArgb(44, 125, 255));
        e.Graphics.FillPath(brush, path);
        using var ink = new SolidBrush(UiTheme.AccentInk);
        using var font = UiTheme.Brand(15.5f, FontStyle.Bold);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        e.Graphics.DrawString("TV", font, ink, new RectangleF(0, 0, Width, Height), sf);
    }
}

internal enum ChipKind
{
    Waiting,
    Pending,
    Streaming,
    Stopped,
    Error
}

internal sealed class StatusChip : Control
{
    private ChipKind _kind = ChipKind.Waiting;
    private string _label = "等待电视连接";

    public StatusChip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = UiTheme.Ui(10f, FontStyle.Bold);
        Size = new Size(238, 42);
        TabStop = false;
    }

    public void SetStatus(string text, ChipKind kind)
    {
        _label = text;
        _kind = kind;
        AccessibleName = text;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.HeaderEnd);
        var (bg, border, dot) = _kind switch
        {
            ChipKind.Pending => (Color.FromArgb(45, 37, 18), Color.FromArgb(113, 86, 33), UiTheme.Amber),
            ChipKind.Streaming => (Color.FromArgb(14, 48, 39), Color.FromArgb(38, 116, 92), UiTheme.Green),
            ChipKind.Stopped => (Color.FromArgb(27, 31, 43), Color.FromArgb(62, 72, 94), Color.FromArgb(148, 163, 184)),
            ChipKind.Error => (Color.FromArgb(50, 25, 31), Color.FromArgb(111, 47, 56), Color.FromArgb(252, 165, 165)),
            _ => (Color.FromArgb(14, 35, 46), Color.FromArgb(32, 81, 92), UiTheme.Accent)
        };
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = UiTheme.RoundedRect(rect, Height / 2);
        using var fill = new SolidBrush(bg);
        using var pen = new Pen(border, 1f);
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(pen, path);
        using var dotBrush = new SolidBrush(dot);
        e.Graphics.FillEllipse(dotBrush, 16, Height / 2 - 4, 8, 8);
        var textRect = new Rectangle(32, 0, Width - 40, Height);
        TextRenderer.DrawText(e.Graphics, _label, Font, textRect, dot,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class RoundedPanel : Panel
{
    public int Radius { get; set; } = 18;
    public Color FillColor { get; set; } = UiTheme.Card;
    public Color BorderColor { get; set; } = UiTheme.CardBorder;
    public bool DrawBorder { get; set; } = true;

    public RoundedPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = FillColor;
        Padding = new Padding(20, 18, 20, 18);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Bg);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = UiTheme.RoundedRect(rect, Radius);
        using var fill = new SolidBrush(FillColor);
        e.Graphics.FillPath(fill, path);
        if (DrawBorder)
        {
            using var pen = new Pen(BorderColor, 1f);
            e.Graphics.DrawPath(pen, path);
        }
    }
}

internal sealed class DarkComboBox : ComboBox
{
    public DarkComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        DrawMode = DrawMode.OwnerDrawFixed;
        BackColor = UiTheme.Field;
        ForeColor = UiTheme.Text;
        Font = UiTheme.Ui(9.5f);
        ItemHeight = 28;
        IntegralHeight = false;
        DropDownHeight = 190;
        MaxDropDownItems = 6;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        bool focused = (e.State & DrawItemState.ComboBoxEdit) != 0;
        using var bg = new SolidBrush(selected ? UiTheme.FieldFocus : UiTheme.Field);
        e.Graphics.FillRectangle(bg, e.Bounds);
        if (selected)
        {
            using var accent = new SolidBrush(UiTheme.Accent);
            e.Graphics.FillRectangle(accent, e.Bounds.X, e.Bounds.Y + 5, 3, e.Bounds.Height - 10);
        }
        var textRect = new Rectangle(e.Bounds.X + 9, e.Bounds.Y, e.Bounds.Width - 14, e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, Items[e.Index]?.ToString() ?? "", Font, textRect,
            selected ? Color.White : UiTheme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class ThroughputBar : Control
{
    private double _value;
    private double _target = 1;

    public ThroughputBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(240, 16);
        TabStop = false;
    }

    public void SetValue(double valueMbps, double targetMbps)
    {
        _value = Math.Max(0, valueMbps);
        _target = Math.Max(1, targetMbps);
        Invalidate();
    }

    public void Reset()
    {
        _value = 0;
        _target = 1;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(Parent?.BackColor ?? UiTheme.Card);
        var track = new Rectangle(0, 2, Width - 1, Height - 5);
        using (var path = UiTheme.RoundedRect(track, track.Height / 2))
        using (var bg = new SolidBrush(Color.FromArgb(9, 18, 32)))
        using (var border = new Pen(Color.FromArgb(34, 53, 79), 1f))
        {
            e.Graphics.FillPath(bg, path);
            e.Graphics.DrawPath(border, path);
        }
        double ratio = Math.Clamp(_value / _target, 0, 1);
        if (ratio > 0.005)
        {
            int w = Math.Max(8, (int)Math.Round(track.Width * ratio));
            var fillRect = new Rectangle(track.X, track.Y, Math.Min(w, track.Width), track.Height);
            using var path = UiTheme.RoundedRect(fillRect, fillRect.Height / 2);
            using var fill = new LinearGradientBrush(fillRect, UiTheme.Accent,
                Color.FromArgb(84, 153, 255), LinearGradientMode.Horizontal);
            e.Graphics.FillPath(fill, path);
        }
    }
}

internal static class ControlFactory
{
    public static Button FlatButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = false,
            Height = 44,
            FlatStyle = FlatStyle.Flat,
            Font = UiTheme.Ui(10f, FontStyle.Bold),
            BackColor = primary ? UiTheme.Accent : Color.FromArgb(21, 36, 57),
            ForeColor = primary ? UiTheme.AccentInk : UiTheme.Text,
            Cursor = Cursors.Hand,
            UseVisualStyleBackColor = false,
            TabStop = true
        };
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = primary ? UiTheme.Accent : UiTheme.InputBorder;
        button.FlatAppearance.MouseOverBackColor = primary
            ? Color.FromArgb(77, 236, 215)
            : Color.FromArgb(27, 47, 73);
        button.FlatAppearance.MouseDownBackColor = primary
            ? Color.FromArgb(27, 180, 161)
            : Color.FromArgb(17, 31, 51);
        return button;
    }

    public static Label Label(string text, Font font, Color color, bool autoSize = true)
    {
        return new Label
        {
            Text = text,
            Font = font,
            ForeColor = color,
            BackColor = Color.Transparent,
            AutoSize = autoSize,
            UseMnemonic = false
        };
    }

    public static Label FieldLabel(string text) =>
        Label(text, UiTheme.Ui(8.7f), UiTheme.Muted);
}
