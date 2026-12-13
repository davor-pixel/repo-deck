using RepoDeck.Core.Settings;

namespace RepoDeck.Core.ViewModels;

/// <summary>The switches in the settings menu. Every row reads them, so a change shows everywhere at once.</summary>
public sealed class FeatureToggles : ObservableObject
{
    private bool _showPush;
    private bool _showCommit;
    private bool _showClone;
    private bool _showDelete;
    private bool _showPullAll;
    private bool _autoFetch;
    private int _autoFetchMinutes;
    private AppTheme _theme;
    private RepoView _view;

    public FeatureToggles(AppSettings settings)
    {
        _showPush = settings.ShowPush;
        _showCommit = settings.ShowCommit;
        _showClone = settings.ShowClone;
        _showDelete = settings.ShowDelete;
        _showPullAll = settings.ShowPullAll;
        _autoFetch = settings.AutoFetch;
        _autoFetchMinutes = Math.Clamp(settings.AutoFetchMinutes, 1, 240);
        _theme = settings.Theme;
        _view = settings.View;
    }

    /// <summary>Flat list, grouped by folder, or your own groups.</summary>
    public RepoView View
    {
        get => _view;
        set
        {
            if (SetField(ref _view, value))
            {
                OnPropertyChanged(nameof(IsViewFlat));
                OnPropertyChanged(nameof(IsViewFolder));
                OnPropertyChanged(nameof(IsViewCustom));
                OnPropertyChanged(nameof(IsGrouped));
            }
        }
    }

    // For the three buttons of the view switch; picking one unpicks the others.
    public bool IsViewFlat { get => View == RepoView.Flat; set => PickView(RepoView.Flat, value, nameof(IsViewFlat)); }
    public bool IsViewFolder { get => View == RepoView.Folder; set => PickView(RepoView.Folder, value, nameof(IsViewFolder)); }
    public bool IsViewCustom { get => View == RepoView.Custom; set => PickView(RepoView.Custom, value, nameof(IsViewCustom)); }

    /// <summary>True in the two views that show groups.</summary>
    public bool IsGrouped => View != RepoView.Flat;

    private void PickView(RepoView view, bool ticked, string propertyName)
    {
        if (ticked)
        {
            View = view;
        }
        else
        {
            OnPropertyChanged(propertyName);
        }
    }

    public AppTheme Theme
    {
        get => _theme;
        set
        {
            if (SetField(ref _theme, value))
            {
                OnPropertyChanged(nameof(IsThemeSystem));
                OnPropertyChanged(nameof(IsThemeLight));
                OnPropertyChanged(nameof(IsThemeDark));
            }
        }
    }

    // For the three ticked menu items. Unticking the current one keeps it, like radio buttons.
    public bool IsThemeSystem { get => Theme == AppTheme.System; set => PickTheme(AppTheme.System, value, nameof(IsThemeSystem)); }
    public bool IsThemeLight { get => Theme == AppTheme.Light; set => PickTheme(AppTheme.Light, value, nameof(IsThemeLight)); }
    public bool IsThemeDark { get => Theme == AppTheme.Dark; set => PickTheme(AppTheme.Dark, value, nameof(IsThemeDark)); }

    private void PickTheme(AppTheme theme, bool ticked, string propertyName)
    {
        if (ticked)
        {
            Theme = theme;
        }
        else
        {
            OnPropertyChanged(propertyName);
        }
    }

    public bool ShowPush { get => _showPush; set => SetField(ref _showPush, value); }
    public bool ShowCommit { get => _showCommit; set => SetField(ref _showCommit, value); }
    public bool ShowClone { get => _showClone; set => SetField(ref _showClone, value); }
    public bool ShowDelete { get => _showDelete; set => SetField(ref _showDelete, value); }
    public bool ShowPullAll { get => _showPullAll; set => SetField(ref _showPullAll, value); }
    public bool AutoFetch { get => _autoFetch; set => SetField(ref _autoFetch, value); }

    public int AutoFetchMinutes
    {
        get => _autoFetchMinutes;
        set
        {
            if (SetField(ref _autoFetchMinutes, Math.Clamp(value, 1, 240)))
            {
                OnPropertyChanged(nameof(AutoFetchText));
            }
        }
    }

    public string AutoFetchText => $"Fetch every {AutoFetchMinutes} minutes";

    public void CopyTo(AppSettings settings)
    {
        settings.ShowPush = ShowPush;
        settings.ShowCommit = ShowCommit;
        settings.ShowClone = ShowClone;
        settings.ShowDelete = ShowDelete;
        settings.ShowPullAll = ShowPullAll;
        settings.AutoFetch = AutoFetch;
        settings.AutoFetchMinutes = AutoFetchMinutes;
        settings.Theme = Theme;
        settings.View = View;
    }
}
