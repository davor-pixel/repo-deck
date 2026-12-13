namespace RepoDeck.Core.Settings;

/// <summary>A rectangle in WPF units (device-independent pixels).</summary>
public readonly record struct WindowBounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;

    public double Bottom => Top + Height;

    /// <summary>True when all four numbers are real (not NaN or infinity) and the size is positive.</summary>
    public bool IsUsable =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height)
        && Width > 0 && Height > 0;
}

/// <summary>Decides where the window opens, from the bounds saved last time and the monitors there are now.</summary>
public static class WindowPlacement
{
    /// <summary>The window must show at least this much (width, height) on one monitor to count as visible.</summary>
    public const double MinVisibleWidth = 120;

    public const double MinVisibleHeight = 60;

    /// <summary>
    /// Returns the bounds to open the window with, or null to use the default centred size.
    /// Null when nothing is saved, the numbers are unusable (NaN, zero, negative), the size is below
    /// the minimum, or too little of the rectangle is on any monitor. A rectangle that is partly
    /// off a monitor is moved (and, if bigger than the monitor, shrunk) to fit. A rectangle whose
    /// four corners are all on some monitor, such as one spanning two screens, is kept as saved.
    /// </summary>
    public static WindowBounds? Resolve(
        WindowBounds? saved, IReadOnlyList<WindowBounds> workAreas, double minWidth, double minHeight)
    {
        if (saved is not { IsUsable: true } bounds || bounds.Width < minWidth || bounds.Height < minHeight)
        {
            return null;
        }

        var areas = workAreas.Where(a => a.IsUsable).ToList();
        if (areas.Count == 0)
        {
            return null;
        }

        if (CornersOnScreen(bounds, areas))
        {
            return bounds;
        }

        WindowBounds? best = null;
        var bestArea = 0.0;
        foreach (var area in areas)
        {
            var width = Math.Min(bounds.Right, area.Right) - Math.Max(bounds.Left, area.Left);
            var height = Math.Min(bounds.Bottom, area.Bottom) - Math.Max(bounds.Top, area.Top);
            if (width < Math.Min(MinVisibleWidth, bounds.Width) || height < Math.Min(MinVisibleHeight, bounds.Height))
            {
                continue;
            }

            if (width * height > bestArea)
            {
                bestArea = width * height;
                best = area;
            }
        }

        return best is { } target ? Clamp(bounds, target, minWidth, minHeight) : null;
    }

    private static WindowBounds Clamp(WindowBounds bounds, WindowBounds area, double minWidth, double minHeight)
    {
        var width = Math.Max(minWidth, Math.Min(bounds.Width, area.Width));
        var height = Math.Max(minHeight, Math.Min(bounds.Height, area.Height));
        var left = Math.Max(area.Left, Math.Min(bounds.Left, area.Right - width));
        var top = Math.Max(area.Top, Math.Min(bounds.Top, area.Bottom - height));
        return new WindowBounds(left, top, width, height);
    }

    private static bool CornersOnScreen(WindowBounds bounds, List<WindowBounds> areas) =>
        OnScreen(bounds.Left, bounds.Top, areas) && OnScreen(bounds.Right, bounds.Top, areas)
        && OnScreen(bounds.Left, bounds.Bottom, areas) && OnScreen(bounds.Right, bounds.Bottom, areas);

    private static bool OnScreen(double x, double y, List<WindowBounds> areas) =>
        areas.Any(a => x >= a.Left && x <= a.Right && y >= a.Top && y <= a.Bottom);
}
