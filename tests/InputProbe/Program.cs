using System.Text.Json;
using System.Windows.Forms;

namespace InputProbe;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string output = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "tvshow-input-probe.json");
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var form = new Form
        {
            Text = "TVShow Input Probe",
            Width = 920,
            Height = 640,
            Left = 80,
            Top = 80,
            StartPosition = FormStartPosition.Manual,
            TopMost = true,
            FormBorderStyle = FormBorderStyle.None,
            WindowState = FormWindowState.Maximized,
            KeyPreview = false
        };
        var box = new TextBox
        {
            Multiline = true,
            Dock = DockStyle.Fill,
            Font = new Font("Segoe UI", 18f),
            ScrollBars = ScrollBars.Vertical
        };
        form.Controls.Add(box);
        int left = 0, right = 0, wheel = 0;
        void Save()
        {
            try
            {
                File.WriteAllText(output, JsonSerializer.Serialize(new
                {
                    leftClicks = left,
                    rightClicks = right,
                    wheel,
                    text = box.Text
                }));
            }
            catch
            {
            }
        }
        void Down(object? sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) left++;
            else if (e.Button == MouseButtons.Right) right++;
            Save();
        }
        void Wheel(object? sender, MouseEventArgs e)
        {
            if (e.Delta != 0) wheel += Math.Sign(e.Delta);
            Save();
        }
        box.MouseDown += Down;
        form.MouseDown += Down;
        box.MouseWheel += Wheel;
        form.MouseWheel += Wheel;
        box.TextChanged += (_, _) => Save();
        form.Shown += (_, _) =>
        {
            box.Focus();
            Save();
        };
        Application.Run(form);
    }
}
