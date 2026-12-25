using System.Runtime.InteropServices;

namespace DownloadMaster.Services.Queue;

/// <summary>
/// How long the user has not touched keyboard or mouse. Windows, macOS and Linux with X11; null where the
/// system does not tell (Wayland, no desktop), which callers treat as "in use".
/// </summary>
public static class IdleDetector
{
    private static bool _unavailable;

    public static TimeSpan? GetIdleTime()
    {
        if (_unavailable)
            return null;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
                // Both are 32-bit tick counts that wrap after 49 days; the subtraction handles that.
                return GetLastInputInfo(ref info)
                    ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time))
                    : null;
            }

            if (OperatingSystem.IsMacOS())
            {
                // kCGEventSourceStateCombinedSessionState = 0, kCGAnyInputEventType = ~0
                var seconds = CGEventSourceSecondsSinceLastEventType(0, uint.MaxValue);
                return seconds >= 0 ? TimeSpan.FromSeconds(seconds) : null;
            }

            // Under Wayland, XWayland only sees input for its own windows and would report "idle" too early.
            if (OperatingSystem.IsLinux()
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
                && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
                return GetX11IdleTime();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // libXss not installed
        }

        _unavailable = true;
        return null;
    }

    /// <summary>The global limit to use now: lifted while the computer has been idle long enough.</summary>
    public static int EffectiveLimitKbps(int limitKbps, bool onlyWhenInUse, int idleMinutes, TimeSpan? idle) =>
        onlyWhenInUse && idle is { } time && time >= TimeSpan.FromMinutes(Math.Max(1, idleMinutes)) ? 0 : limitKbps;

    private static TimeSpan? GetX11IdleTime()
    {
        var display = XOpenDisplay(null);
        if (display == IntPtr.Zero)
            return null;

        var info = IntPtr.Zero;
        try
        {
            info = XScreenSaverAllocInfo();
            if (info == IntPtr.Zero || XScreenSaverQueryInfo(display, XDefaultRootWindow(display), info) == 0)
                return null;
            var idle = Marshal.PtrToStructure<XScreenSaverInfo>(info).Idle;
            return TimeSpan.FromMilliseconds((ulong)idle);
        }
        finally
        {
            if (info != IntPtr.Zero)
                XFree(info);
            XCloseDisplay(display);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XScreenSaverInfo
    {
        public nuint Window;
        public int State;
        public int Kind;
        public nuint TilOrSince;
        public nuint Idle;
        public nuint EventMask;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")]
    private static extern double CGEventSourceSecondsSinceLastEventType(int state, uint eventType);

    [DllImport("libX11.so.6")]
    private static extern IntPtr XOpenDisplay(string? name);

    [DllImport("libX11.so.6")]
    private static extern int XCloseDisplay(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern nuint XDefaultRootWindow(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XFree(IntPtr data);

    [DllImport("libXss.so.1")]
    private static extern IntPtr XScreenSaverAllocInfo();

    [DllImport("libXss.so.1")]
    private static extern int XScreenSaverQueryInfo(IntPtr display, nuint drawable, IntPtr info);
}
