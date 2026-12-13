using System.Windows;
using RepoDeck.Core.Settings;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace RepoDeck;

/// <summary>Applies the theme from settings. System follows Windows, also when Windows changes later.</summary>
public static class ThemeSwitcher
{
    private const WindowBackdropType Backdrop = WindowBackdropType.Mica;
    private static readonly HashSet<Window> Watched = [];

    public static void Apply(AppTheme theme, Window? window = null)
    {
        var applied = theme switch
        {
            AppTheme.Light => ApplicationTheme.Light,
            AppTheme.Dark => ApplicationTheme.Dark,
            _ => SystemIsDark() ? ApplicationTheme.Dark : ApplicationTheme.Light,
        };
        ApplicationThemeManager.Apply(applied, Backdrop, true);

        if (window is null || !window.IsLoaded)
        {
            return;
        }

        if (theme == AppTheme.System && Watched.Add(window))
        {
            SystemThemeWatcher.Watch(window, Backdrop, true);
        }
        else if (theme != AppTheme.System && Watched.Remove(window))
        {
            SystemThemeWatcher.UnWatch(window);
        }
    }

    private static bool SystemIsDark()
    {
        SystemThemeManager.UpdateSystemThemeCache();
        return SystemThemeManager.GetCachedSystemTheme() is SystemTheme.Dark or SystemTheme.Glow
            or SystemTheme.CapturedMotion or SystemTheme.HCBlack or SystemTheme.HC1 or SystemTheme.HC2;
    }
}
