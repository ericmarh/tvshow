using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace VddProbe;

internal static class Program
{
    private const string InterfaceGuid = "{00b41627-04c4-429e-a26e-0265cf50c8fa}";
    private const uint IoctlAdd = 0x0022e004, IoctlRemove = 0x0022a008, IoctlUpdate = 0x0022a00c, IoctlVersion = 0x0022e010;
    private static IntPtr _handle;

    [StructLayout(LayoutKind.Sequential)]
    private struct OVERLAPPED
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr hEvent;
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

    private static int Main(string[] args)
    {
        _handle = Open();
        Console.WriteLine("handle=" + _handle);
        if (_handle == IntPtr.Zero || _handle == new IntPtr(-1)) return 1;
        int mode = args.Length > 0 ? int.Parse(args[0]) : 0;
        int hold = args.Length > 1 ? int.Parse(args[1]) : 20;
        if (mode == 0)
        {
            int index = IoControl(IoctlAdd);
            Console.WriteLine("add index=" + index);
            IoControl(IoctlUpdate);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < hold)
            {
                Thread.Sleep(250);
                IoControl(IoctlUpdate);
            }
            Console.WriteLine("removing " + index + " => " + IoControl(IoctlRemove, 2, index));
            IoControl(IoctlUpdate);
            Thread.Sleep(300);
        }
        else if (mode == 1)
        {
            Console.WriteLine("remove0=" + IoControl(IoctlRemove, 2, 0));
            IoControl(IoctlUpdate);
        }
        else if (mode == 2)
        {
            Console.WriteLine("version=" + IoControl(IoctlVersion));
        }
        CloseHandle(_handle);
        return 0;
    }

    private static IntPtr Open()
    {
        using var key = Registry.LocalMachine.OpenSubKey(
            @"SYSTEM\CurrentControlSet\Control\DeviceClasses\" + InterfaceGuid);
        if (key != null)
        {
            foreach (string name in key.GetSubKeyNames())
            {
                string p = name.StartsWith("##?#") ? @"\\?\" + name.Substring(4) : name;
                Console.WriteLine("try " + p);
                IntPtr h = CreateFileW(p, 0xC0000000u, 3u, IntPtr.Zero, 3u,
                    0x00000080u | 0x40000000u | 0x08000000u, IntPtr.Zero);
                if (h != IntPtr.Zero && h != new IntPtr(-1)) return h;
                Console.WriteLine("CreateFile err=" + Marshal.GetLastWin32Error());
            }
        }
        return IntPtr.Zero;
    }

    private static int IoControl(uint code, int inputLen = 0, int inputValue = 0)
    {
        byte[] input = new byte[32];
        if (inputLen == 2)
        {
            input[0] = (byte)((inputValue >> 8) & 0xff);
            input[1] = (byte)(inputValue & 0xff);
        }
        int[] output = new int[1];
        OVERLAPPED ov = default;
        ov.hEvent = CreateEventA(IntPtr.Zero, false, false, null);
        bool ok = DeviceIoControl(_handle, code, input, 32, output, 4, out int returned, ref ov);
        int err = Marshal.GetLastWin32Error();
        if (!ok && err != 997)
            Console.WriteLine("DeviceIoControl err=" + err + " " + new Win32Exception(err).Message);
        GetOverlappedResult(_handle, ref ov, out uint transferred, true);
        CloseHandle(ov.hEvent);
        if (code != IoctlUpdate) Console.WriteLine($"ioctl {code:x} ok={ok} out={output[0]} n={transferred}");
        return output[0];
    }
}
