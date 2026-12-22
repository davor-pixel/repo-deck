using System.Windows;

namespace RepoDeck;

/// <summary>
/// Lets only one RepoDeck run per Windows user session. The first instance owns a named mutex and
/// waits on a named event; a second start signals that event and exits, and the first instance
/// then brings its window to the front.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    // "Local\" names are per user session, so two users on one PC don't block each other.
    private const string DefaultName = @"Local\RepoDeck.SingleInstance";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle? _registration;

    private SingleInstance(Mutex mutex, EventWaitHandle showEvent, Action? onShowRequested)
    {
        _mutex = mutex;
        _showEvent = showEvent;
        if (onShowRequested is not null)
        {
            _registration = ThreadPool.RegisterWaitForSingleObject(
                showEvent, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    /// <summary>
    /// Returns the owner when this is the first instance. Otherwise asks the running one to show its
    /// window and returns null; the caller should then exit. <paramref name="onShowRequested"/> runs on a
    /// pool thread, so it must hand over to the UI thread itself.
    /// </summary>
    /// <param name="outOfReach">
    /// True when the running RepoDeck was started as administrator or by another user: Windows then
    /// doesn't let this one ask it for its window.
    /// </param>
    /// <param name="name">Tests pass their own, so they don't meet a RepoDeck that is really running.</param>
    public static SingleInstance? TryStart(Action onShowRequested, out bool outOfReach, string name = DefaultName)
    {
        outOfReach = false;
        EventWaitHandle? showEvent = null;
        Mutex mutex;
        try
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
            mutex = new Mutex(false, name + ".Mutex");
        }
        catch (UnauthorizedAccessException)
        {
            showEvent?.Dispose();
            outOfReach = true;
            return null;
        }

        bool owned;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            // The previous instance crashed; the mutex is ours now.
            owned = true;
        }

        if (!owned)
        {
            showEvent.Set();
            mutex.Dispose();
            showEvent.Dispose();
            return null;
        }

        return new SingleInstance(mutex, showEvent, onShowRequested);
    }

    /// <summary>Restores a minimised window and brings it to the front. Call on the UI thread.</summary>
    public static void Activate(Window? window)
    {
        if (window is null)
        {
            return;
        }

        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Show();
        window.Activate();

        // Windows may refuse to move a window to the front for a background process; flashing it
        // on top for a moment gets around that.
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        _showEvent.Dispose();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released from another thread than the one that took it; the OS frees it when the process ends.
        }

        _mutex.Dispose();
    }
}
