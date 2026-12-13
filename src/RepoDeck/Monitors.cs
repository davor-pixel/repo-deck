using System.Runtime.InteropServices;
using System.Windows;
using RepoDeck.Core.Settings;

namespace RepoDeck;

/// <summary>
/// Reads the monitors' working areas (the screen minus the taskbar) in WPF units.
/// RepoDeck has no DPI manifest, so Windows treats it as "system DPI aware": every monitor is
/// scaled with the same factor (the DPI of the primary monitor when you signed in) and WPF's
/// Left/Top/Width/Height are the physical pixels divided by that one factor. Dividing the monitor
/// rectangles by the same factor therefore matches WPF exactly, also with several monitors.
/// </summary>
internal static class Monitors
{
    public static IReadOnlyList<WindowBounds> GetWorkAreas()
    {
        var areas = new List<WindowBounds>();
        try
        {
            var scale = GetDpiForSystem() is var dpi and > 0 ? 96.0 / dpi : 1.0;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var r = info.Work;
                    areas.Add(new WindowBounds(r.Left * scale, r.Top * scale, (r.Right - r.Left) * scale, (r.Bottom - r.Top) * scale));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
        {
            areas.Clear();
        }

        if (areas.Count == 0)
        {
            // Fall back to the whole desktop as one rectangle (primary monitor's WPF units).
            areas.Add(new WindowBounds(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight));
        }

        return areas;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}
