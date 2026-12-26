using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace TvShow.Sender;

/// <summary>
/// Injects remote mouse/keyboard events received from an authorized TVShow
/// session into the current interactive Windows desktop using SendInput-family
/// user32 calls (mouse_event/keybd_event). Only called when the sender's
/// "Allow remote control" setting was enabled for that session.
/// </summary>
internal static class RemoteInputInjector
{
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseWheel = 0x0800;
    private const uint MouseHWheel = 0x1000;
    private const uint MouseAbsolute = 0x8000;
    private const uint MouseVirtualDesk = 0x4000;
    private const uint KeyUp = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extraInfo);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extraInfo);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetCursorPos(int x, int y);

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    public static void Inject(JsonObject o)
    {
        string action = GetString(o, "action");
        switch (action)
        {
            case "move":
                MoveRelative(GetInt(o, "dx"), GetInt(o, "dy"));
                break;
            case "move_abs":
                MoveAbsolute(GetDouble(o, "x"), GetDouble(o, "y"));
                break;
            case "button":
                Button(GetString(o, "button"), GetBool(o, "down"));
                break;
            case "click":
                Click(GetString(o, "button"));
                break;
            case "wheel":
                Wheel(GetInt(o, "delta"), false);
                break;
            case "hwheel":
                Wheel(GetInt(o, "delta"), true);
                break;
            case "vk":
                VirtualKey(GetInt(o, "vk"), GetInt(o, "mods"));
                break;
        }
    }

    private static void MoveRelative(int dx, int dy)
    {
        dx = Math.Clamp(dx, -400, 400);
        dy = Math.Clamp(dy, -400, 400);
        if (dx == 0 && dy == 0) return;
        // Absolute cursor positioning avoids Windows pointer acceleration for
        // TV remote D-pad steps (mouse_event relative moves were far too fast).
        if (GetCursorPos(out NativePoint p) && SetCursorPos(p.X + dx, p.Y + dy)) return;
        mouse_event(MouseMove, dx, dy, 0, UIntPtr.Zero);
    }

    private static void MoveAbsolute(double nx, double ny)
    {
        nx = Math.Clamp(nx, 0.0, 1.0);
        ny = Math.Clamp(ny, 0.0, 1.0);
        int vx = GetSystemMetrics(SmXVirtualScreen);
        int vy = GetSystemMetrics(SmYVirtualScreen);
        int vw = GetSystemMetrics(SmCxVirtualScreen);
        int vh = GetSystemMetrics(SmCyVirtualScreen);
        if (vw <= 1 || vh <= 1) return;
        int px = vx + (int)Math.Round(nx * (vw - 1));
        int py = vy + (int)Math.Round(ny * (vh - 1));
        int absX = (int)Math.Round((px - vx) * 65535.0 / (vw - 1));
        int absY = (int)Math.Round((py - vy) * 65535.0 / (vh - 1));
        mouse_event(MouseMove | MouseAbsolute | MouseVirtualDesk, absX, absY, 0, UIntPtr.Zero);
    }

    private static void Button(string name, bool down)
    {
        uint flag;
        switch (name)
        {
            case "left": flag = down ? MouseLeftDown : MouseLeftUp; break;
            case "right": flag = down ? MouseRightDown : MouseRightUp; break;
            case "middle": flag = down ? MouseMiddleDown : MouseMiddleUp; break;
            default: return;
        }
        mouse_event(flag, 0, 0, 0, UIntPtr.Zero);
    }

    private static void Click(string name)
    {
        string button = name is "right" or "middle" ? name : "left";
        Button(button, true);
        Thread.Sleep(15);
        Button(button, false);
    }

    private static void Wheel(int delta, bool horizontal)
    {
        delta = Math.Clamp(delta, -2400, 2400);
        if (delta == 0) return;
        mouse_event(horizontal ? MouseHWheel : MouseWheel, 0, 0, delta, UIntPtr.Zero);
    }

    private static void VirtualKey(int vk, int mods)
    {
        if (vk <= 0 || vk > 254) return;
        var pressed = new List<byte>();
        if ((mods & 1) != 0) { keybd_event(0xA2, 0, 0, UIntPtr.Zero); pressed.Add(0xA2); } // Ctrl
        if ((mods & 2) != 0) { keybd_event(0xA4, 0, 0, UIntPtr.Zero); pressed.Add(0xA4); } // Alt
        if ((mods & 4) != 0) { keybd_event(0xA0, 0, 0, UIntPtr.Zero); pressed.Add(0xA0); } // Shift
        if ((mods & 8) != 0) { keybd_event(0x5B, 0, 0, UIntPtr.Zero); pressed.Add(0x5B); } // Left Win
        keybd_event((byte)vk, 0, 0, UIntPtr.Zero);
        Thread.Sleep(8);
        keybd_event((byte)vk, 0, KeyUp, UIntPtr.Zero);
        for (int i = pressed.Count - 1; i >= 0; i--) keybd_event(pressed[i], 0, KeyUp, UIntPtr.Zero);
    }

    private static string GetString(JsonObject o, string key)
    {
        try { return o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : ""; }
        catch { return ""; }
    }

    private static int GetInt(JsonObject o, string key)
    {
        try
        {
            if (o[key] is not JsonValue v) return 0;
            if (v.TryGetValue<int>(out var i)) return i;
            if (v.TryGetValue<long>(out var l)) return (int)Math.Clamp(l, int.MinValue, int.MaxValue);
            if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
            if (v.TryGetValue<string>(out var s) && int.TryParse(s, out var p)) return p;
            return 0;
        }
        catch { return 0; }
    }

    private static double GetDouble(JsonObject o, string key)
    {
        try
        {
            if (o[key] is not JsonValue v) return 0;
            if (v.TryGetValue<double>(out var d)) return d;
            if (v.TryGetValue<long>(out var l)) return l;
            return 0;
        }
        catch { return 0; }
    }

    private static bool GetBool(JsonObject o, string key)
    {
        try { return o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b; }
        catch { return false; }
    }

}
