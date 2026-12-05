using System.Runtime.InteropServices;

namespace H08Multispectral;

internal sealed record DisplayMonitor(nint Handle, string Name, NativeRect Bounds, NativeRect WorkArea, bool Primary)
{
    public static IReadOnlyList<DisplayMonitor> GetAll()
    {
        var monitors = new List<DisplayMonitor>();
        MonitorCallback callback = (nint handle, nint _, ref NativeRect rect, nint data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), DeviceName = string.Empty };
            if (GetMonitorInfo(handle, ref info))
                monitors.Add(new DisplayMonitor(handle, info.DeviceName, info.Bounds, info.WorkArea, (info.Flags & 1) != 0));
            return true;
        };
        EnumDisplayMonitors(0, 0, callback, 0);
        return monitors.OrderByDescending(monitor => monitor.Primary).ToArray();
    }

    public static void Place(nint window, DisplayMonitor monitor)
    {
        var rect = monitor.WorkArea;
        SetWindowPos(window, 0, rect.Left, rect.Top, rect.Width, rect.Height, 0x0014);
    }

    public static void SetMaximizedBounds(nint window, nint pointer)
    {
        var handle = MonitorFromWindow(window, 2);
        var monitor = GetAll().FirstOrDefault(item => item.Handle == handle);
        if (monitor is null) return;
        var info = Marshal.PtrToStructure<MinMaxInfo>(pointer);
        info.MaxPosition = new NativePoint(monitor.WorkArea.Left - monitor.Bounds.Left, monitor.WorkArea.Top - monitor.Bounds.Top);
        info.MaxSize = new NativePoint(monitor.WorkArea.Width, monitor.WorkArea.Height);
        // Track limits cannot exceed a small panel's actual work area.
        info.MinTrackSize = new NativePoint(Math.Min(640, monitor.WorkArea.Width), Math.Min(400, monitor.WorkArea.Height));
        Marshal.StructureToPtr(info, pointer, false);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds;
        public NativeRect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    private delegate bool MonitorCallback(nint monitor, nint device, ref NativeRect rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint device, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left, Top, Right, Bottom;
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint(int x, int y)
{
    public int X = x;
    public int Y = y;
}
