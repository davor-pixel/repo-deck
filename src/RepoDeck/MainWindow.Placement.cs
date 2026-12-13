using System.ComponentModel;
using System.Windows;
using RepoDeck.Core.Settings;
using RepoDeck.Core.ViewModels;

namespace RepoDeck;

// Remembers the window's position, size and maximized state between runs.
public partial class MainWindow
{
    /// <summary>Moves and sizes the window to where it was last time. Call before the window is shown.</summary>
    public void RestorePlacement(AppSettings settings)
    {
        WindowBounds? target;
        try
        {
            target = WindowPlacement.Resolve(settings.WindowBounds, Monitors.GetWorkAreas(), MinWidth, MinHeight);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            target = null;
        }

        if (target is not { } bounds)
        {
            return; // Keep the default size, centred on the screen.
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        if (settings.WindowMaximized == true)
        {
            // The values above become the size the window returns to when it is un-maximized.
            WindowState = WindowState.Maximized;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || DataContext is not MainViewModel viewModel)
        {
            return;
        }

        try
        {
            // RestoreBounds is the normal-state rectangle even while the window is maximized or minimized.
            var r = RestoreBounds;
            if (!r.IsEmpty)
            {
                viewModel.SaveWindowPlacement(new WindowBounds(r.Left, r.Top, r.Width, r.Height), WindowState == WindowState.Maximized);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not being able to remember the position must never stop the window from closing.
        }
    }
}
