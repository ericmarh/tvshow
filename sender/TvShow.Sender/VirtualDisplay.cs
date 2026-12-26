using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TvShow.Sender;

/// <summary>
/// Creates an extended Windows desktop on the Parsec Virtual Display Driver
/// (VDD 0.45, device interface GUID 00b41627-...), sets mode/orientation and
/// arranges it next to the primary display. The VDD requires periodic UPDATE
/// IOCTLs (~once per second) or the virtual monitor disappears, so a keep-alive
/// thread runs while a manager instance is alive.
///
/// The IOCTL protocol and DEVMODE handling are adapted from nomi-san/parsec-vdd
/// (MIT License, Copyright (c) 2023 Nguyen Duy).
/// </summary>
internal static class VirtualDisplayManager
{
    private const string InterfaceGuid = "{00b41627-04c4-429e-a26e-0265cf50c8fa}";
    private static readonly object Gate = new();
    private static VirtualDisplayState? _active;

    public static Action<string>? LogSink { get; set; }

    public static bool IsActive
    {
        get { lock (Gate) return _active != null; }
    }

    public static int Ensure(VirtualDisplayOptions options)
    {
        lock (Gate)
        {
            if (_active != null)
            {
                if (_active.Options == options) return _active.OutputIndex;
                Log("外置显示器参数变化，重新创建虚拟显示器。");
                _active.Dispose();
                _active = null;
            }
            _active = VirtualDisplayState.Create(options);
            Log($"外置显示器已就绪：{options.EffectiveWidth}×{options.EffectiveHeight}@{options.RefreshHz} Hz" +
                $" · {(options.Portrait ? "竖屏" : "横屏")} · 主屏{PlacementLabel(options.Placement)}" +
                $" · Windows 显示 {_active.ScreenDeviceName} · 采集输出索引 {_active.OutputIndex}");
            return _active.OutputIndex;
        }
    }

    public static void Remove()
    {
        lock (Gate)
        {
            if (_active == null) return;
            _active.Dispose();
            _active = null;
            Log("外置虚拟显示器已移除。");
        }
    }

    private static string PlacementLabel(VirtualDisplayPlacement placement) => placement switch
    {
        VirtualDisplayPlacement.Left => "左侧",
        VirtualDisplayPlacement.Above => "上方",
        VirtualDisplayPlacement.Below => "下方",
        _ => "右侧"
    };

    private static void Log(string message)
    {
        try { LogSink?.Invoke(message); } catch { }
    }

    private sealed class VirtualDisplayState : IDisposable
    {
        private const uint IoctlAdd = 0x0022e004;
        private const uint IoctlRemove = 0x0022a008;
        private const uint IoctlUpdate = 0x0022a00c;
        private const uint DmPosition = 0x20;
        private const uint DmDisplayOrientation = 0x80;
        private const uint DmPelsWidth = 0x80000;
        private const uint DmPelsHeight = 0x100000;
        private const uint DmDisplayFrequency = 0x400000;
        private const uint CdsUpdateRegistry = 0x1;

        private readonly object _ioGate = new();
        private IntPtr _handle;
        private volatile bool _keepAlive = true;
        private Thread? _keepAliveThread;
        private int _driverIndex;
        private bool _disposed;

        public VirtualDisplayOptions Options { get; }
        public string ScreenDeviceName { get; private set; }
        public int OutputIndex { get; }

        private VirtualDisplayState(VirtualDisplayOptions options, IntPtr handle, int driverIndex,
            string screenDeviceName, int outputIndex)
        {
            Options = options;
            _handle = handle;
            _driverIndex = driverIndex;
            ScreenDeviceName = screenDeviceName;
            OutputIndex = outputIndex;
        }

        public static VirtualDisplayState Create(VirtualDisplayOptions options)
        {
            var before = Screen.AllScreens.Select(s => s.DeviceName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            int beforeCount = before.Count;
            IntPtr handle = OpenHandle();
            if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            {
                throw new InvalidOperationException(
                    "未找到 Parsec Virtual Display Driver。请先安装 Parsec VDD 驱动（需要管理员），然后重试。");
            }

            var state = new VirtualDisplayState(options, handle, 0, "", beforeCount);
            try
            {
                state._keepAliveThread = new Thread(state.KeepAliveLoop)
                { IsBackground = true, Name = "TVShow-VddKeepAlive" };
                state._keepAliveThread.Start();
                state._driverIndex = state.IoControl(IoctlAdd);
                state.IoControl(IoctlUpdate);
                if (state._driverIndex < 0)
                    throw new InvalidOperationException("虚拟显示驱动拒绝添加显示器（index=" + state._driverIndex + "）");

                string device = "";
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.Elapsed < TimeSpan.FromSeconds(9))
                {
                    Thread.Sleep(150);
                    foreach (Screen screen in Screen.AllScreens)
                    {
                        if (!before.Contains(screen.DeviceName))
                        {
                            device = screen.DeviceName;
                            break;
                        }
                    }
                    if (device.Length > 0) break;
                }
                if (device.Length == 0)
                    throw new InvalidOperationException("虚拟显示器已添加，但 Windows 未在 9 秒内显示新屏幕。");

                state.ScreenDeviceName = device;
                state.ApplyModeAndPlacement(device, options);
                return state;
            }
            catch
            {
                state.Dispose();
                throw;
            }
        }

        private void ApplyModeAndPlacement(string device, VirtualDisplayOptions options)
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>(), dmDeviceName = "", dmFormName = "" };
            bool enumerated = false;
            for (int i = 0; i < 30 && !enumerated; i++)
            {
                enumerated = EnumDisplaySettings(device, -1, ref dm);
                if (!enumerated) Thread.Sleep(150);
            }
            if (!enumerated)
                throw new InvalidOperationException("无法读取新虚拟显示器的显示模式。");

            int desiredOrientation = options.Portrait ? 1 : 0;
            dm.dmDisplayOrientation = desiredOrientation;
            // Use the final effective dimensions directly. The Parsec VDD
            // remembers the previous orientation across add/remove cycles, so
            // swapping based on the current orientation produced an invalid
            // 1080x1920 landscape mode (DISP_CHANGE_BADMODE) after a portrait
            // session. Width/Height in options are the landscape base size.
            dm.dmPelsWidth = options.EffectiveWidth;
            dm.dmPelsHeight = options.EffectiveHeight;
            dm.dmDisplayFrequency = options.RefreshHz;
            dm.dmFields |= (int)(DmPelsWidth | DmPelsHeight | DmDisplayFrequency | DmDisplayOrientation);
            int change = ChangeDisplaySettingsEx(device, ref dm, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
            if (change != 0) throw new InvalidOperationException("设置虚拟显示器模式失败（代码 " + change + "）。");

            Rect bounds = WaitForBounds(device, options.EffectiveWidth, options.EffectiveHeight);
            Rectangle primary = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 2560, 1080);
            int x, y;
            switch (options.Placement)
            {
                case VirtualDisplayPlacement.Left: x = primary.Left - bounds.Width; y = primary.Top; break;
                case VirtualDisplayPlacement.Above: x = primary.Left; y = primary.Top - bounds.Height; break;
                case VirtualDisplayPlacement.Below: x = primary.Left; y = primary.Bottom; break;
                default: x = primary.Right; y = primary.Top; break;
            }

            if (EnumDisplaySettings(device, -1, ref dm))
            {
                dm.dmPositionX = x;
                dm.dmPositionY = y;
                dm.dmFields |= (int)DmPosition;
                int posChange = ChangeDisplaySettingsEx(device, ref dm, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
                if (posChange != 0)
                {
                    // Position is a convenience; mode/orientation are still applied.
                    try { LogSink?.Invoke("设置外置显示器位置失败（代码 " + posChange + "），保持系统默认位置。"); } catch { }
                }
                else
                {
                    Thread.Sleep(350);
                }
            }
            Thread.Sleep(250);
        }

        private struct Rect
        {
            public int Width;
            public int Height;
        }

        private static Rect WaitForBounds(string device, int expectedWidth, int expectedHeight)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(5))
            {
                foreach (Screen screen in Screen.AllScreens)
                {
                    if (screen.DeviceName.Equals(device, StringComparison.OrdinalIgnoreCase))
                        return new Rect { Width = screen.Bounds.Width, Height = screen.Bounds.Height };
                }
                Thread.Sleep(150);
            }
            foreach (Screen screen in Screen.AllScreens)
            {
                if (screen.DeviceName.Equals(device, StringComparison.OrdinalIgnoreCase))
                    return new Rect { Width = screen.Bounds.Width, Height = screen.Bounds.Height };
            }
            return new Rect { Width = expectedWidth, Height = expectedHeight };
        }

        private void KeepAliveLoop()
        {
            while (_keepAlive && !_disposed)
            {
                try
                {
                    Thread.Sleep(300);
                    if (_keepAlive && !_disposed) IoControl(IoctlUpdate);
                }
                catch
                {
                    if (!_keepAlive || _disposed) return;
                    Thread.Sleep(500);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _keepAlive = false;
            try { _keepAliveThread?.Join(1000); } catch { }
            if (_handle != IntPtr.Zero && _handle != new IntPtr(-1))
            {
                try
                {
                    if (_driverIndex >= 0)
                    {
                        byte[] data = new byte[32];
                        data[0] = (byte)((_driverIndex >> 8) & 0xFF);
                        data[1] = (byte)(_driverIndex & 0xFF);
                        IoControlRaw(IoctlRemove, data);
                        IoControl(IoctlUpdate);
                    }
                }
                catch { }
                CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
        }

        private int IoControl(uint code)
        {
            return IoControlRaw(code, new byte[32]);
        }

        private int IoControlRaw(uint code, byte[] input)
        {
            lock (_ioGate)
            {
                if (_handle == IntPtr.Zero) return 0;
                int[] output = new int[1];
                OVERLAPPED ov = default;
                ov.hEvent = CreateEventA(IntPtr.Zero, false, false, null);
                try
                {
                    bool ok = DeviceIoControl(_handle, code, input, input.Length, output, 4, out _, ref ov);
                    int err = Marshal.GetLastWin32Error();
                    if (!ok && err != 997)
                        throw new Win32Exception(err, "Virtual display IOCTL failed");
                    GetOverlappedResult(_handle, ref ov, out _, true);
                    return output[0];
                }
                finally
                {
                    if (ov.hEvent != IntPtr.Zero) CloseHandle(ov.hEvent);
                }
            }
        }

        private static IntPtr OpenHandle()
        {
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\DeviceClasses\" + InterfaceGuid);
                if (key != null)
                {
                    foreach (string name in key.GetSubKeyNames())
                    {
                        string path = name.StartsWith("##?#", StringComparison.Ordinal)
                            ? @"\\?\" + name.Substring(4) : name;
                        IntPtr handle = CreateFileW(path, 0xC0000000u, 3u, IntPtr.Zero, 3u,
                            0x00000080u | 0x40000000u | 0x08000000u, IntPtr.Zero);
                        if (handle != IntPtr.Zero && handle != new IntPtr(-1)) return handle;
                    }
                }
            }
            catch
            {
            }
            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OVERLAPPED
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr hEvent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[] input, int inputSize,
        int[] output, int outputSize, out int bytesReturned, ref OVERLAPPED overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(IntPtr device, ref OVERLAPPED overlapped,
        out uint transferred, bool wait);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateEventA(IntPtr attributes, bool manualReset, bool initialState, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern int ChangeDisplaySettingsEx(string? deviceName, ref DEVMODE devMode,
        IntPtr hwnd, uint flags, IntPtr lParam);
}
